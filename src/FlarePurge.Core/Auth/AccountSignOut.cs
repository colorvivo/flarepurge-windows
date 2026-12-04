using System;
using System.Collections.Generic;
using System.Linq;

namespace FlarePurge.Core.Auth;

/// <summary>
/// The one way to sign out of an account (audit W-06). Before, the sidebar,
/// Settings and the zone list each removed accounts their own way: the sidebar
/// left the account's cached zones (names, plan, Cloudflare account name) on disk
/// and in the tray, and no path pruned the account's favourites.
///
/// Order matters: the account is removed from the store FIRST, so if a later step
/// fails the token is at worst orphaned — and <see cref="KeychainReconciler"/>
/// removes orphans on the next launch — rather than leaving an account that
/// points at a deleted token.
/// </summary>
public static class AccountSignOut
{
    public sealed record Result(
        bool AccountRemoved,
        string? NewActiveAccountId,
        int RemainingAccounts,
        int FavoritesRemoved);

    public static Result SignOut(
        IAccountStore store,
        IKeychainProvider keychain,
        IZoneCacheStore zoneCache,
        string accountId)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(keychain);
        ArgumentNullException.ThrowIfNull(zoneCache);
        ArgumentException.ThrowIfNullOrEmpty(accountId);

        var accounts = store.LoadAccounts();
        var target = accounts.FirstOrDefault(a => string.Equals(a.Id, accountId, StringComparison.Ordinal));
        var remaining = accounts.Where(a => !string.Equals(a.Id, accountId, StringComparison.Ordinal)).ToArray();

        // Legacy favourites carry no owner (pre-C4). Attribute one to this account
        // only when its zone is in this account's cached list and in no remaining
        // account's cache, so a zone shared by two accounts keeps its favourite.
        var ownZoneIds = ZoneIds(zoneCache, accountId);
        var otherZoneIds = remaining.SelectMany(a => ZoneIds(zoneCache, a.Id)).ToHashSet(StringComparer.Ordinal);

        // 1) Drop the account and fix the active selection.
        if (target is not null) store.SaveAccounts(remaining);
        var active = store.GetActiveAccountId();
        string? newActive = active;
        if (active is null
            || string.Equals(active, accountId, StringComparison.Ordinal)
            || remaining.All(a => !string.Equals(a.Id, active, StringComparison.Ordinal)))
        {
            newActive = remaining.FirstOrDefault()?.Id;
            if (!string.Equals(newActive, active, StringComparison.Ordinal))
                store.SetActiveAccountId(newActive);
        }

        // 2) Token.
        if (target is not null) keychain.Delete(target.TokenKeychainAccount);

        // 3) Cached zones of that account.
        zoneCache.Delete(accountId);

        // 4) Its favourites.
        var favorites = store.GetFavorites();
        var kept = favorites.Where(f => !BelongsTo(f, accountId, ownZoneIds, otherZoneIds)).ToArray();
        var removedFavs = favorites.Count - kept.Length;
        if (removedFavs > 0) store.SaveFavorites(kept);

        return new Result(target is not null, newActive, remaining.Length, removedFavs);
    }

    private static bool BelongsTo(FavoriteZone fav, string accountId, ISet<string> ownZoneIds, ISet<string> otherZoneIds)
    {
        if (fav.AccountId is { Length: > 0 } owner)
            return string.Equals(owner, accountId, StringComparison.Ordinal);
        return ownZoneIds.Contains(fav.Id) && !otherZoneIds.Contains(fav.Id);
    }

    private static HashSet<string> ZoneIds(IZoneCacheStore zoneCache, string accountId)
        => (zoneCache.Get(accountId)?.Zones ?? [])
            .Select(z => z.Id)
            .ToHashSet(StringComparer.Ordinal);
}
