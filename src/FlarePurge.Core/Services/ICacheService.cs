using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FlarePurge.Core.Models;
using FlarePurge.Core.Purge;

namespace FlarePurge.Core.Services;

/// <summary>
/// Cache purges. Every method waits (reporting a countdown through
/// <c>progress</c>) when Cloudflare's rate limit is hit, instead of failing,
/// until <c>ct</c> is cancelled.
/// </summary>
public interface ICacheService
{
    /// <summary>Purges the whole zone. Throws <see cref="Api.CloudflareApiException"/> on failure or cancellation.</summary>
    Task<CachePurgeResult> PurgeEverythingAsync(string zoneId, CancellationToken ct = default, IProgress<PurgeProgress>? progress = null);

    /// <summary>Purges URLs in requests of <see cref="PurgeBatchRunner.MaxItemsPerRequest"/>; failures are reported per chunk.</summary>
    Task<CachePurgeBatchResult> PurgeUrlsAsync(string zoneId, IReadOnlyList<string> urls, CancellationToken ct = default, IProgress<PurgeProgress>? progress = null);

    /// <summary>Purges hostnames in requests of <see cref="PurgeBatchRunner.MaxItemsPerRequest"/>; failures are reported per chunk.</summary>
    Task<CachePurgeBatchResult> PurgeHostsAsync(string zoneId, IReadOnlyList<string> hosts, CancellationToken ct = default, IProgress<PurgeProgress>? progress = null);
}
