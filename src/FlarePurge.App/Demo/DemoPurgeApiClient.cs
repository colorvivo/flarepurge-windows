using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FlarePurge.Core.Api;
using FlarePurge.Core.Models;

namespace FlarePurge.App.Demo;

/// <summary>
/// Demo stand-in for the API client behind the app's <see cref="Core.Services.CacheService"/>:
/// answers purge_cache without any network, so the demo runs the real
/// batching, waiting and history code. Hostname and purge-everything requests
/// count against <see cref="DemoRateWindow"/>; URL purges do not (the Free
/// plan allows 800 URLs per second).
/// </summary>
internal sealed class DemoPurgeApiClient : IApiClient
{
    // demo-slow.flag in LocalState: purges take 1-5 s depending on the zone, so a
    // bulk purge can be cancelled half-way by hand (U-4).
    private static readonly bool Slow = FlagExists("demo-slow.flag");

    private static bool FlagExists(string name)
    {
        try
        {
            return System.IO.File.Exists(System.IO.Path.Combine(
                Windows.Storage.ApplicationData.Current.LocalFolder.Path, name));
        }
        catch
        {
            return false;
        }
    }

    public Task<ApiResponse<T>> GetAsync<T>(
        string path, IReadOnlyList<(string Key, string Value)>? query = null, CancellationToken ct = default)
        => throw new CloudflareApiException(new CloudflareApiError.Unknown("demo: no data for this request"));

    public Task<ApiResponse<T>> PostAsync<TBody, T>(string path, TBody body, CancellationToken ct = default)
        => PostOnceAsync<TBody, T>(path, body, ct);

    public async Task<ApiResponse<T>> PostOnceAsync<TBody, T>(string path, TBody body, CancellationToken ct = default)
    {
        if (body is not CachePurgeRequest request || typeof(T) != typeof(CachePurgeResult))
            throw new CloudflareApiException(new CloudflareApiError.Unknown("demo: unsupported request"));

        var delay = request.PurgeEverything == true ? (SlowDelay(path) ?? 650) : 420;
        try
        {
            await Task.Delay(delay, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw new CloudflareApiException(new CloudflareApiError.Cancelled());
        }

        if (request.PurgeEverything == true || request.Hosts is not null)
            DemoRateWindow.Take();

        var kind = request.PurgeEverything == true ? "everything" : request.Hosts is not null ? "hosts" : "urls";
        object result = new CachePurgeResult(
            $"demo-{kind}-{Math.Abs(path.GetHashCode()):x8}-{DateTime.UtcNow:HHmmssfff}");
        return new ApiResponse<T>(true, [], [], (T)result, null);
    }

    private static int? SlowDelay(string path)
        => Slow ? 1000 * (1 + (int)((uint)StringComparer.Ordinal.GetHashCode(path) % 5)) : null;
}
