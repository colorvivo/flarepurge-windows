using System;
using System.Collections.Generic;
using System.Linq;

namespace FlarePurge.Core.Auth;

/// <summary>A zone currently visible in the list (the active account's zones)
/// together with its current favorite flag. Decouples the merge logic below from
/// the WinUI ViewModel so it can be unit-tested in the Core test project.</summary>
public readonly record struct VisibleZone(string Id, string Name, bool IsFavorite);

/// <summary>
/// Rebuilds the single GLOBAL favorites list after the user toggled favorites on
/// the ACTIVE account's visible zones.
///
/// Audit C1 (data loss): favorites live in one global list, but the visible zones
/// only ever belong to the active account. Deriving the whole list from the
/// visible zones would permanently wipe the favorites of every OTHER account (and
/// of any zone the server filtered out). Instead we preserve every existing
/// favorite whose zone is not currently visible, then recompute the visible ones
/// from their flag — reusing the existing entry (and its <c>AddedAt</c>) when the
/// zone stays a favorite so silent refreshes don't churn timestamps.
/// </summary>
public static class FavoritesMerge
{
    public static IReadOnlyList<FavoriteZone> Merge(
        IReadOnlyList<FavoriteZone> existing,
        IReadOnlyList<VisibleZone> visibleZones,
        string? ownerAccountId,
        DateTimeOffset now)
    {
        // Keep the stored order (it numbers Ctrl+1..9 and the tray) and tolerate
        // repeated ids: ToDictionary threw on them.
        var favoriteNow = visibleZones
            .GroupBy(z => z.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<FavoriteZone>();

        // Existing entries, in order: other accounts' favourites survive untouched;
        // a visible one stays (with its AddedAt) only if it is still a favourite.
        foreach (var f in existing)
        {
            if (!seen.Add(f.Id)) continue;
            if (!favoriteNow.TryGetValue(f.Id, out var v) || v.IsFavorite) result.Add(f);
        }

        // New favourites go to the end. They record the owning account (audit C4)
        // so the tray can purge with that account's token.
        foreach (var z in visibleZones)
        {
            if (z.IsFavorite && seen.Add(z.Id)) result.Add(new FavoriteZone(z.Id, z.Name, ownerAccountId, now));
        }
        return result.ToArray();
    }
}
