using System;
using System.Collections.Generic;
using System.Linq;

namespace FlarePurge.Core.Auth;

/// <summary>
/// Reads from the new store first and falls back to the legacy one, writes only
/// to the new store (audit W-02). While a migration is incomplete — a slot that
/// failed to move, or a launch where the migration didn't run — tokens keep
/// working, and every save or delete converges towards the new store.
/// </summary>
public sealed class FallbackKeychain(IKeychainProvider primary, IKeychainProvider legacy) : IKeychainProvider
{
    private readonly IKeychainProvider _primary = primary ?? throw new ArgumentNullException(nameof(primary));
    private readonly IKeychainProvider _legacy = legacy ?? throw new ArgumentNullException(nameof(legacy));

    public void Save(string token, string forAccount)
    {
        _primary.Save(token, forAccount);
        try { _legacy.Delete(forAccount); } catch { /* stale legacy copy; migration retries */ }
    }

    public string? LoadToken(string forAccount)
        => _primary.LoadToken(forAccount) ?? SafeLegacy(() => _legacy.LoadToken(forAccount));

    public void Delete(string account)
    {
        _primary.Delete(account);
        try { _legacy.Delete(account); } catch { }
    }

    public void DeleteAll()
    {
        _primary.DeleteAll();
        try { _legacy.DeleteAll(); } catch { }
    }

    public IReadOnlyList<string> ListAccounts()
        => _primary.ListAccounts()
            .Concat(SafeLegacy(() => _legacy.ListAccounts()) ?? [])
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    private static T? SafeLegacy<T>(Func<T> read)
    {
        try { return read(); } catch { return default; }
    }
}
