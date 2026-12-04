using System;
using System.Collections.Generic;
using System.Linq;
using FlarePurge.Core.Models;

namespace FlarePurge.Core.Auth;

/// <summary>
/// The secondary line shown under an account in the sidebar (U-9). It used to be
/// the account's internal keychain slot (a GUID), which means nothing to anyone.
/// Now it is the Cloudflare account name(s) the token reaches, and nothing at all
/// when that would only repeat the label or is not known.
/// </summary>
public static class AccountDetails
{
    /// <summary>Distinct, non-empty account names in first-seen order.</summary>
    public static IReadOnlyList<string> NamesFrom(IEnumerable<string?> names)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var raw in names)
        {
            var name = raw?.Trim();
            if (string.IsNullOrEmpty(name) || !seen.Add(name)) continue;
            result.Add(name);
        }
        return result;
    }

    public static IReadOnlyList<string> NamesFrom(IEnumerable<Zone> zones)
        => NamesFrom(zones.Select(z => z.AccountName));

    /// <summary>
    /// Text for the sidebar, or null to show nothing: when no name is known, or
    /// when the only name is the label itself.
    /// </summary>
    public static string? Subtitle(StoredAccount account)
    {
        var names = account.CloudflareAccountNames;
        if (names is null || names.Count == 0) return null;
        if (names.Count == 1 && string.Equals(names[0].Trim(), account.Label.Trim(), StringComparison.OrdinalIgnoreCase))
            return null;
        return string.Join(", ", names);
    }

    /// <summary>
    /// The accounts with <paramref name="accountId"/>'s names replaced, or null
    /// when nothing would change (so callers skip the write).
    /// </summary>
    public static IReadOnlyList<StoredAccount>? WithNames(
        IReadOnlyList<StoredAccount> accounts, string accountId, IReadOnlyList<string> names)
    {
        if (names.Count == 0) return null;
        var changed = false;
        var updated = new StoredAccount[accounts.Count];
        for (var i = 0; i < accounts.Count; i++)
        {
            var a = accounts[i];
            if (a.Id == accountId && !(a.CloudflareAccountNames ?? []).SequenceEqual(names, StringComparer.Ordinal))
            {
                updated[i] = a with { CloudflareAccountNames = names };
                changed = true;
            }
            else
            {
                updated[i] = a;
            }
        }
        return changed ? updated : null;
    }
}
