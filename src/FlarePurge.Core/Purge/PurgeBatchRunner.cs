using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FlarePurge.Core.Api;

namespace FlarePurge.Core.Purge;

/// <summary>What a purge run is doing right now, for the screen that started it.</summary>
public abstract record PurgeProgress
{
    private PurgeProgress() { }

    /// <summary>Sending request <paramref name="Request"/> (1-based) of <paramref name="Total"/>.</summary>
    public sealed record Sending(int Request, int Total) : PurgeProgress;

    /// <summary>Cloudflare's rate limit was hit; waiting <paramref name="Remaining"/> before resending that request.</summary>
    public sealed record Waiting(TimeSpan Remaining, int Request, int Total) : PurgeProgress;
}

/// <summary>
/// Outcome of a run. Requests are sent in order and the run stops at the first
/// failure, so the first <see cref="Sent"/> requests went through and the rest
/// did not (they can be sent again).
/// </summary>
public sealed record PurgeRunResult(
    int Requests,
    int Sent,
    string? FirstId,
    CloudflareApiError? Failure,
    bool Cancelled)
{
    public bool Success => Failure is null && !Cancelled && Sent == Requests;
}

/// <summary>
/// Sends a purge in as many requests as needed and, when Cloudflare's rate
/// limit is hit (HTTP 429, or error 1134 mapped to
/// <see cref="CloudflareApiError.RateLimited"/>), waits with a visible
/// countdown and resends instead of failing. The caller can cancel at any
/// point; what was not sent is reported in the result.
/// </summary>
public sealed class PurgeBatchRunner
{
    /// <summary>
    /// "Max operations per request": 100 on every plan for URLs, hostnames,
    /// tags and prefixes (Enterprise allows 500 URLs; 100 is safe everywhere).
    /// https://developers.cloudflare.com/cache/how-to/purge-cache/#availability-and-limits
    /// </summary>
    public const int MaxItemsPerRequest = 100;

    /// <summary>
    /// Wait used when Cloudflare gives no Retry-After. The Free plan allows 5
    /// hostname/tag/prefix/everything requests per minute per account (bucket
    /// of 25), so a token comes back every 12 s; paid plans refill far faster.
    /// https://developers.cloudflare.com/cache/how-to/purge-cache/#availability-and-limits
    /// </summary>
    public static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(12);

    /// <summary>
    /// Longest single wait taken from a Retry-After (the countdown is always on
    /// screen). Same cap in the macOS/iOS and Android apps: 2 minutes.
    /// </summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Rate-limit waits in a row for one request. The answer after the last
    /// wait, if still rate-limited, ends the run with the limit. Same cap in the
    /// macOS/iOS and Android apps: 5 waits.
    /// </summary>
    public const int MaxConsecutiveWaits = 5;

    /// <summary>Attempts for one request on a transient error (timeout, network, 5xx).</summary>
    public const int MaxTransientAttempts = 3;

    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <param name="delay">Waits a step of the countdown; tests pass a fake clock.</param>
    public PurgeBatchRunner(Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _delay = delay ?? Task.Delay;
    }

    /// <summary>Splits <paramref name="items"/> into requests of at most <see cref="MaxItemsPerRequest"/>.</summary>
    public static IReadOnlyList<IReadOnlyList<string>> Batches(IReadOnlyList<string> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var batches = new List<IReadOnlyList<string>>((items.Count + MaxItemsPerRequest - 1) / MaxItemsPerRequest);
        for (var i = 0; i < items.Count; i += MaxItemsPerRequest)
        {
            var size = Math.Min(MaxItemsPerRequest, items.Count - i);
            var batch = new string[size];
            for (var j = 0; j < size; j++) batch[j] = items[i + j];
            batches.Add(batch);
        }
        return batches;
    }

    /// <summary>
    /// Sends each batch once with <paramref name="send"/> (which returns the
    /// purge id), in order, waiting on rate limits.
    /// </summary>
    public async Task<PurgeRunResult> RunAsync(
        IReadOnlyList<IReadOnlyList<string>> batches,
        Func<IReadOnlyList<string>, CancellationToken, Task<string?>> send,
        IProgress<PurgeProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(batches);
        ArgumentNullException.ThrowIfNull(send);
        string? firstId = null;
        var sent = 0;

        for (var i = 0; i < batches.Count; i++)
        {
            var limited = 0;
            var transient = 0;
            while (true)
            {
                if (ct.IsCancellationRequested)
                    return new PurgeRunResult(batches.Count, sent, firstId, null, Cancelled: true);
                progress?.Report(new PurgeProgress.Sending(i + 1, batches.Count));
                try
                {
                    var id = await send(batches[i], ct).ConfigureAwait(false);
                    firstId ??= id;
                    sent++;
                    break;
                }
                catch (CloudflareApiException ex) when (ex.Error is CloudflareApiError.Cancelled || ct.IsCancellationRequested)
                {
                    return new PurgeRunResult(batches.Count, sent, firstId, null, Cancelled: true);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return new PurgeRunResult(batches.Count, sent, firstId, null, Cancelled: true);
                }
                catch (CloudflareApiException ex) when (ex.Error is CloudflareApiError.RateLimited rate
                                                        && ++limited <= MaxConsecutiveWaits)
                {
                    if (!await WaitAsync(WaitFor(rate), i + 1, batches.Count, progress, ct).ConfigureAwait(false))
                        return new PurgeRunResult(batches.Count, sent, firstId, null, Cancelled: true);
                }
                catch (CloudflareApiException ex) when (ex.Error is not CloudflareApiError.RateLimited
                                                        && ex.Error.IsRetriable
                                                        && ++transient < MaxTransientAttempts)
                {
                    // Short silent backoff (1 s, 2 s) on a timeout, network blip or 5xx.
                    try { await _delay(TimeSpan.FromSeconds(transient), ct).ConfigureAwait(false); }
                    catch (OperationCanceledException)
                    {
                        return new PurgeRunResult(batches.Count, sent, firstId, null, Cancelled: true);
                    }
                }
                catch (CloudflareApiException ex)
                {
                    return new PurgeRunResult(batches.Count, sent, firstId, ex.Error, Cancelled: false);
                }
            }
        }

        return new PurgeRunResult(batches.Count, sent, firstId, null, Cancelled: false);
    }

    /// <summary>How long to wait after a rate-limited answer.</summary>
    public static TimeSpan WaitFor(CloudflareApiError.RateLimited rate)
        => rate.RetryAfter is { } ra && ra > TimeSpan.Zero
            ? (ra < MaxWait ? ra : MaxWait)
            : DefaultWait;

    // Counts down a second at a time so the screen can show it.
    private async Task<bool> WaitAsync(TimeSpan wait, int request, int total, IProgress<PurgeProgress>? progress, CancellationToken ct)
    {
        var remaining = TimeSpan.FromSeconds(Math.Ceiling(wait.TotalSeconds));
        try
        {
            while (remaining > TimeSpan.Zero)
            {
                progress?.Report(new PurgeProgress.Waiting(remaining, request, total));
                var step = remaining < TimeSpan.FromSeconds(1) ? remaining : TimeSpan.FromSeconds(1);
                await _delay(step, ct).ConfigureAwait(false);
                remaining -= step;
            }
            return !ct.IsCancellationRequested;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
