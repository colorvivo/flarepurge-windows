using System;

namespace FlarePurge.Core.Auth;

/// <summary>
/// Moves tokens from the legacy store (PasswordVault) to the new one (DPAPI file
/// in LocalState) — audit W-02. Per slot: read legacy → write new → read the new
/// one back and compare → only then delete the legacy entry. Any failure leaves
/// the legacy entry in place, so a token is never lost; running it again is safe
/// (idempotent) and simply finishes what is left.
/// </summary>
public static class KeychainMigration
{
    public sealed record Result(int Migrated, int AlreadyPresent, int Failed);

    public static Result Migrate(IKeychainProvider legacy, IKeychainProvider target)
    {
        ArgumentNullException.ThrowIfNull(legacy);
        ArgumentNullException.ThrowIfNull(target);

        int migrated = 0, already = 0, failed = 0;
        foreach (var slot in legacy.ListAccounts())
        {
            try
            {
                var token = legacy.LoadToken(slot);
                if (string.IsNullOrEmpty(token)) { failed++; continue; } // unreadable: keep it.

                var existing = target.LoadToken(slot);
                if (existing is null)
                {
                    target.Save(token, slot);
                    if (!string.Equals(target.LoadToken(slot), token, StringComparison.Ordinal))
                    {
                        failed++; // write didn't round-trip: keep the legacy copy.
                        continue;
                    }
                    migrated++;
                }
                else
                {
                    // The new store already has this slot. It only ever gets written
                    // through the new store (which then removes the legacy copy), so
                    // its value is the newer one; the legacy entry is stale.
                    already++;
                }

                legacy.Delete(slot);
            }
            catch
            {
                failed++;
            }
        }
        return new Result(migrated, already, failed);
    }
}
