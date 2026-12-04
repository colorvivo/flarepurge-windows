using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FlarePurge.Core.Api;
using FlarePurge.Core.Models;
using FlarePurge.Core.Purge;
using FlarePurge.Core.Status;

namespace FlarePurge.Core.Services;

// killSwitch (audit W-05): when the remote kill switch is on, every purge fails
// fast with CloudflareApiError.ServiceDisabled before any request is sent — so
// the tray, bulk purges and any path that outlives the window swap honour it.
//
// Requests go out once each (IApiClient.PostOnceAsync) through PurgeBatchRunner,
// which waits visibly on rate limits instead of the client's silent retries.
public sealed class CacheService(
    IApiClient client,
    IKillSwitch? killSwitch = null,
    Func<TimeSpan, CancellationToken, Task>? delay = null) : ICacheService
{
    public const int MaxItemsPerRequest = PurgeBatchRunner.MaxItemsPerRequest;

    private readonly IApiClient _client = client ?? throw new ArgumentNullException(nameof(client));
    private readonly IKillSwitch? _killSwitch = killSwitch;
    private readonly PurgeBatchRunner _runner = new(delay);

    public async Task<CachePurgeResult> PurgeEverythingAsync(
        string zoneId, CancellationToken ct = default, IProgress<PurgeProgress>? progress = null)
    {
        _killSwitch?.ThrowIfDisabled();
        IReadOnlyList<IReadOnlyList<string>> single = [Array.Empty<string>()];
        var run = await _runner.RunAsync(
            single,
            (_, token) => SendAsync(zoneId, CachePurgeRequest.Everything, token),
            progress, ct).ConfigureAwait(false);
        if (run.Cancelled) throw new CloudflareApiException(new CloudflareApiError.Cancelled());
        if (run.Failure is { } failure) throw new CloudflareApiException(failure);
        return new CachePurgeResult(run.FirstId!);
    }

    public Task<CachePurgeBatchResult> PurgeUrlsAsync(
        string zoneId, IReadOnlyList<string> urls, CancellationToken ct = default, IProgress<PurgeProgress>? progress = null)
    {
        if (urls is null || urls.Count == 0)
            throw new CloudflareApiException(new CloudflareApiError.Unknown("No URLs provided"));
        return PurgeItemsAsync(zoneId, urls, CachePurgeRequest.FromFiles, ct, progress);
    }

    public Task<CachePurgeBatchResult> PurgeHostsAsync(
        string zoneId, IReadOnlyList<string> hosts, CancellationToken ct = default, IProgress<PurgeProgress>? progress = null)
    {
        if (hosts is null || hosts.Count == 0)
            throw new CloudflareApiException(new CloudflareApiError.Unknown("No hosts provided"));
        return PurgeItemsAsync(zoneId, hosts, CachePurgeRequest.FromHosts, ct, progress);
    }

    private async Task<CachePurgeBatchResult> PurgeItemsAsync(
        string zoneId,
        IReadOnlyList<string> items,
        Func<IReadOnlyList<string>, CachePurgeRequest> body,
        CancellationToken ct,
        IProgress<PurgeProgress>? progress)
    {
        _killSwitch?.ThrowIfDisabled();
        var batches = PurgeBatchRunner.Batches(items);
        var ids = new List<string?>(batches.Count);
        var run = await _runner.RunAsync(
            batches,
            async (batch, token) =>
            {
                var id = await SendAsync(zoneId, body(batch), token).ConfigureAwait(false);
                ids.Add(id);
                return id;
            },
            progress, ct).ConfigureAwait(false);

        var outcomes = new List<CachePurgeBatchResult.ChunkOutcome>(batches.Count);
        for (var i = 0; i < batches.Count; i++)
        {
            outcomes.Add(i < run.Sent
                ? new CachePurgeBatchResult.ChunkOutcome(i, batches[i], ids[i], null)
                : new CachePurgeBatchResult.ChunkOutcome(i, batches[i], null,
                    run.Failure ?? new CloudflareApiError.Cancelled()));
        }
        return new CachePurgeBatchResult(outcomes, run.Cancelled);
    }

    private async Task<string?> SendAsync(string zoneId, CachePurgeRequest request, CancellationToken ct)
    {
        // Checked per request: the kill switch can flip during a long wait.
        _killSwitch?.ThrowIfDisabled();
        var response = await _client.PostOnceAsync<CachePurgeRequest, CachePurgeResult>(
            Endpoints.PurgeCache(zoneId), request, ct).ConfigureAwait(false);
        return response.Result?.Id
            ?? throw new CloudflareApiException(new CloudflareApiError.Decoding("nil result for purge_cache"));
    }
}
