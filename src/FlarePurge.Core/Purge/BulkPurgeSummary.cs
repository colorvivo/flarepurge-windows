using System;
using System.Collections.Generic;
using System.Linq;

namespace FlarePurge.Core.Purge;

/// <summary>One zone's result inside a bulk purge.</summary>
public sealed record BulkPurgeItem(string Name, bool Success, bool Cancelled, string Message);

/// <summary>
/// Result of a bulk purge. Counts every requested zone as purged, failed or
/// not sent (U-4): cancelling half-way used to count only the zones that had
/// finished, so 4 purged out of 9 read as "4 zones purged", a full success.
/// </summary>
public sealed record BulkPurgeSummary(
    int Requested,
    int Purged,
    IReadOnlyList<(string Name, string Message)> Failures)
{
    public static readonly BulkPurgeSummary Empty = new(0, 0, Array.Empty<(string, string)>());

    public int Failed => Failures.Count;
    public int NotSent => Requested - Purged - Failed;
    public bool IsFullSuccess => Requested > 0 && Purged == Requested;
    public bool WasCancelled => NotSent > 0;

    public static BulkPurgeSummary From(int requested, IEnumerable<BulkPurgeItem> items)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(requested);
        var list = items.ToArray();
        // A request cut by the cancellation never reached Cloudflare as far as the
        // user can tell: it is "not sent", not a failure to explain.
        var finished = list.Where(i => !i.Cancelled).ToArray();
        var purged = finished.Count(i => i.Success);
        var failures = finished
            .Where(i => !i.Success)
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .Select(i => (i.Name, i.Message))
            .ToArray();
        if (purged + failures.Length > requested)
            throw new ArgumentException("more results than requested zones", nameof(items));
        return new BulkPurgeSummary(requested, purged, failures);
    }
}
