using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FlarePurge.Core.Api;
using FlarePurge.Core.Edition;
using FlarePurge.Core.Models;
using FlarePurge.Core.Status;

namespace FlarePurge.App.Demo;

/// <summary>
/// Demo stand-in for zone-level requests: answers like Cloudflare's purge
/// endpoints without any network (reads have no demo answers). It shares the app demo's Free-plan-like limit
/// (<see cref="DemoRateWindow"/>) so the waiting path can be seen by hand.
/// Honours the kill switch like the real sender.
/// </summary>
internal sealed class DemoZoneRequestSender(IKillSwitch killSwitch) : IZoneRequestSender
{
    public async Task<ApiResponse<TResult>> PostOnceAsync<TBody, TResult>(
        string zoneId, string operation, TBody body, CancellationToken ct = default)
    {
        Endpoints.ZoneOperation(zoneId, operation);
        killSwitch.ThrowIfDisabled();
        await Task.Delay(450, ct).ConfigureAwait(false);

        DemoRateWindow.Take();

        if (typeof(TResult) != typeof(CachePurgeResult))
            throw new CloudflareApiException(new CloudflareApiError.Unknown("demo: unsupported result type"));
        var id = $"demo-{operation}-{DateTime.UtcNow:HHmmssfff}";
        object result = new CachePurgeResult(id);
        return new ApiResponse<TResult>(true, [], [], (TResult)result, null);
    }

    // Reads have no demo answers here: an edition that wants sample data
    // checks IHostContext.IsDemoMode and supplies its own.
    public Task<ApiResponse<TResult>> GetAsync<TResult>(
        string zoneId, string? subPath, IReadOnlyList<(string Key, string Value)>? query = null, CancellationToken ct = default)
    {
        Endpoints.ZoneResource(zoneId, subPath);
        killSwitch.ThrowIfDisabled();
        return Task.FromException<ApiResponse<TResult>>(
            new CloudflareApiException(new CloudflareApiError.Unknown("demo: no data for this request")));
    }

    public Task<TResult> PostGraphQLOnceAsync<TBody, TResult>(TBody body, CancellationToken ct = default)
    {
        killSwitch.ThrowIfDisabled();
        return Task.FromException<TResult>(
            new CloudflareApiException(new CloudflareApiError.Unknown("demo: no data for this request")));
    }
}
