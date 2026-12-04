using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FlarePurge.Core.Api;
using FlarePurge.Core.Status;

namespace FlarePurge.Core.Edition;

/// <summary>
/// Generic, authenticated requests to zone-level Cloudflare endpoints (and
/// the GraphQL API), through
/// the app's own pipeline: the pinned HTTP client, the active account's
/// token (never handed out), the kill switch and the typed error mapping.
/// An edition module defines its own request and response types.
/// </summary>
public interface IZoneRequestSender
{
    /// <summary>
    /// POSTs <paramref name="body"/> to <c>/zones/{zoneId}/{operation}</c> once.
    /// Rate limits are thrown as <see cref="CloudflareApiError.RateLimited"/>
    /// right away (no silent retry), so the caller can show the wait.
    /// Throws <see cref="CloudflareApiException"/> on any failure, including
    /// <see cref="CloudflareApiError.ServiceDisabled"/> when the kill switch is on.
    /// </summary>
    Task<ApiResponse<TResult>> PostOnceAsync<TBody, TResult>(
        string zoneId,
        string operation,
        TBody body,
        CancellationToken ct = default);

    /// <summary>
    /// GETs <c>/zones/{zoneId}</c> (empty <paramref name="subPath"/>) or
    /// <c>/zones/{zoneId}/{subPath}</c>, read-only, with the app's usual retry
    /// on rate limits and transient errors. Every segment of the sub-path must
    /// be path-safe. Throws <see cref="CloudflareApiException"/> on failure
    /// (a missing permission is <see cref="CloudflareApiError.Forbidden"/>).
    /// </summary>
    Task<ApiResponse<TResult>> GetAsync<TResult>(
        string zoneId,
        string? subPath,
        IReadOnlyList<(string Key, string Value)>? query = null,
        CancellationToken ct = default);

    /// <summary>
    /// POSTs a query to Cloudflare's GraphQL API once. The answer is returned
    /// as sent (<c>{"data":…,"errors":…}</c>), since GraphQL can report errors
    /// with HTTP 200; HTTP errors are thrown as <see cref="CloudflareApiException"/>.
    /// </summary>
    Task<TResult> PostGraphQLOnceAsync<TBody, TResult>(
        TBody body,
        CancellationToken ct = default);
}

/// <summary>Default <see cref="IZoneRequestSender"/> over the app's <see cref="IApiClient"/>.</summary>
public sealed class ZoneRequestSender(IApiClient client, IKillSwitch killSwitch) : IZoneRequestSender
{
    private readonly IApiClient _client = client ?? throw new ArgumentNullException(nameof(client));
    private readonly IKillSwitch _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));

    public Task<ApiResponse<TResult>> PostOnceAsync<TBody, TResult>(
        string zoneId,
        string operation,
        TBody body,
        CancellationToken ct = default)
    {
        var path = Endpoints.ZoneOperation(zoneId, operation);
        _killSwitch.ThrowIfDisabled();
        return _client.PostOnceAsync<TBody, TResult>(path, body, ct);
    }

    public Task<ApiResponse<TResult>> GetAsync<TResult>(
        string zoneId,
        string? subPath,
        IReadOnlyList<(string Key, string Value)>? query = null,
        CancellationToken ct = default)
    {
        var path = Endpoints.ZoneResource(zoneId, subPath);
        _killSwitch.ThrowIfDisabled();
        return _client.GetAsync<TResult>(path, query, ct);
    }

    public Task<TResult> PostGraphQLOnceAsync<TBody, TResult>(
        TBody body,
        CancellationToken ct = default)
    {
        _killSwitch.ThrowIfDisabled();
        return _client.PostRawOnceAsync<TBody, TResult>(Endpoints.GraphQL, body, ct);
    }
}
