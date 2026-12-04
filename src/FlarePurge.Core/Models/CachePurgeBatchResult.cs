using System;
using System.Collections.Generic;
using System.Linq;
using FlarePurge.Core.Api;

namespace FlarePurge.Core.Models;

/// <summary>
/// Result of a URL or host purge sent in several requests. Chunks that did not
/// go through (failed, cancelled, or not sent after a failure) keep their items
/// in <see cref="PendingItems"/> so the user can send them again.
/// </summary>
public sealed record CachePurgeBatchResult(IReadOnlyList<CachePurgeBatchResult.ChunkOutcome> Chunks, bool Cancelled = false)
{
    public sealed record ChunkOutcome(int ChunkIndex, IReadOnlyList<string> Items, string? PurgeId, CloudflareApiError? Failure)
    {
        public int UrlCount => Items.Count;
        public bool IsSuccess => Failure is null;
    }

    public int SuccessCount => Chunks.Count(c => c.IsSuccess);
    public int FailureCount => Chunks.Count - SuccessCount;
    public bool IsFullSuccess => FailureCount == 0 && !Cancelled;
    public string? FirstPurgeId => Chunks.FirstOrDefault(c => c.PurgeId is not null)?.PurgeId;

    /// <summary>The error that stopped the run (null when it was cancelled or fully succeeded).</summary>
    public CloudflareApiError? FirstFailure => Chunks
        .Select(c => c.Failure)
        .FirstOrDefault(f => f is not null and not CloudflareApiError.Cancelled);

    /// <summary>Items that were not purged, in their original order.</summary>
    public IReadOnlyList<string> PendingItems => Chunks.Where(c => !c.IsSuccess).SelectMany(c => c.Items).ToArray();

    /// <summary>Items that were purged.</summary>
    public int PurgedItemCount => Chunks.Where(c => c.IsSuccess).Sum(c => c.Items.Count);
}
