using System;
using System.Collections.Generic;
using System.Linq;

namespace FlarePurge.Core.Auth;

/// <summary>
/// Single-zone edits of the global favourites list. Every operation keeps the
/// stored order (a new favourite goes to the end, nothing is re-sorted), is
/// idempotent and tolerates a list that already holds duplicate ids, so the
/// same edit can safely arrive twice (TwoWay binding + Click, a recycled list
/// container re-raising Checked) without changing anything.
/// </summary>
public static class FavoritesEditor
{
    public static IReadOnlyList<FavoriteZone> Set(
        IReadOnlyList<FavoriteZone> existing,
        string zoneId,
        string zoneName,
        bool favorite,
        string? ownerAccountId,
        DateTimeOffset now)
    {
        var list = Dedupe(existing);
        var present = list.Any(f => string.Equals(f.Id, zoneId, StringComparison.Ordinal));
        if (favorite == present) return list.Count == existing.Count ? existing : list;
        return favorite
            ? [.. list, new FavoriteZone(zoneId, zoneName, ownerAccountId, now)]
            : list.Where(f => !string.Equals(f.Id, zoneId, StringComparison.Ordinal)).ToArray();
    }

    /// <summary>
    /// After a successful zone fetch for <paramref name="ownerAccountId"/>, drops
    /// that account's favourites whose zone no longer exists. Favourites owned by
    /// other accounts, or with no recorded owner (pre-1.7.3), are kept.
    /// </summary>
    public static IReadOnlyList<FavoriteZone> PruneMissing(
        IReadOnlyList<FavoriteZone> existing,
        string ownerAccountId,
        IEnumerable<string> liveZoneIds)
    {
        var live = liveZoneIds.ToHashSet(StringComparer.Ordinal);
        var kept = Dedupe(existing)
            .Where(f => !string.Equals(f.AccountId, ownerAccountId, StringComparison.Ordinal) || live.Contains(f.Id))
            .ToArray();
        return kept.Length == existing.Count ? existing : kept;
    }

    /// <summary>Order in which favourites are shown and numbered (Ctrl+1..9, tray).</summary>
    public static IReadOnlyList<string> OrderedIds(IReadOnlyList<FavoriteZone> existing)
        => Dedupe(existing).Select(f => f.Id).ToArray();

    private static IReadOnlyList<FavoriteZone> Dedupe(IReadOnlyList<FavoriteZone> list)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = list.Where(f => seen.Add(f.Id)).ToArray();
        return result.Length == list.Count ? list : result;
    }
}
