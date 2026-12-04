using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using FlarePurge.Core.Json;
using FlarePurge.Core.Net;

namespace FlarePurge.Core.Api;

public sealed class ApiClient : IApiClient
{
    // Upper bound on a single API response body. A full 200-zone listing with all
    // metadata is well under 1 MB; 16 MB is generous headroom while still capping a
    // runaway or hostile stream (audit N3).
    internal const long MaxResponseBytes = 16 * 1024 * 1024;

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        TypeInfoResolver = JsonTypeInfoResolver.Combine(
            CoreJsonContext.Default,
            new DefaultJsonTypeInfoResolver()),
        PropertyNamingPolicy = null,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;
    private readonly RateLimiter _rateLimiter;
    private readonly Func<CancellationToken, ValueTask<string?>> _tokenProvider;
    private readonly INetworkStatus _network;

    /// <param name="http">Pinned client with the API base address.</param>
    /// <param name="rateLimiter">Retry and backoff policy.</param>
    /// <param name="tokenProvider">The bearer token for each request (null: none).</param>
    /// <param name="network">
    /// What Windows says about the network. With no connection at all a request
    /// fails at once instead of waiting for DNS and four retries (15–40 s with a
    /// spinner); with a network but no internet it is tried once, without
    /// retries. Defaults to always online.
    /// </param>
    public ApiClient(
        HttpClient http,
        RateLimiter rateLimiter,
        Func<CancellationToken, ValueTask<string?>> tokenProvider,
        INetworkStatus? network = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _rateLimiter = rateLimiter ?? throw new ArgumentNullException(nameof(rateLimiter));
        _tokenProvider = tokenProvider ?? throw new ArgumentNullException(nameof(tokenProvider));
        _network = network ?? AlwaysOnline.Instance;
    }

    public static ApiClient MakeDefault(Func<CancellationToken, ValueTask<string?>> tokenProvider)
    {
        var handler = new CertificatePinningHandler();
        var http = new HttpClient(handler)
        {
            BaseAddress = Endpoints.Base,
            Timeout = TimeSpan.FromSeconds(30),
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("FlarePurge/1.0 (Windows)");
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return new ApiClient(http, new RateLimiter(), tokenProvider);
    }

    public Task<ApiResponse<T>> GetAsync<T>(
        string path,
        IReadOnlyList<(string Key, string Value)>? query = null,
        CancellationToken ct = default)
    {
        return ExecuteWithRetryAsync(async token =>
        {
            using var req = await BuildRequestAsync(HttpMethod.Get, path, query, body: null, bodyType: typeof(object), token).ConfigureAwait(false);
            return await SendAsync<T>(req, token).ConfigureAwait(false);
        }, ct);
    }

    public Task<ApiResponse<T>> PostAsync<TBody, T>(
        string path,
        TBody body,
        CancellationToken ct = default)
    {
        return ExecuteWithRetryAsync(async token =>
        {
            using var req = await BuildRequestAsync(HttpMethod.Post, path, query: null, body: body, bodyType: typeof(TBody), token).ConfigureAwait(false);
            return await SendAsync<T>(req, token).ConfigureAwait(false);
        }, ct);
    }

    public async Task<ApiResponse<T>> PostOnceAsync<TBody, T>(
        string path,
        TBody body,
        CancellationToken ct = default)
    {
        using var req = await BuildRequestAsync(HttpMethod.Post, path, query: null, body: body, bodyType: typeof(TBody), ct).ConfigureAwait(false);
        return await SendAsync<T>(req, ct).ConfigureAwait(false);
    }

    public async Task<T> PostRawOnceAsync<TBody, T>(
        string path,
        TBody body,
        CancellationToken ct = default)
    {
        using var req = await BuildRequestAsync(HttpMethod.Post, path, query: null, body: body, bodyType: typeof(TBody), ct).ConfigureAwait(false);
        return await SendRawAsync<T>(req, ct).ConfigureAwait(false);
    }

    private async Task<ApiResponse<T>> ExecuteWithRetryAsync<T>(
        Func<CancellationToken, Task<ApiResponse<T>>> send,
        CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await send(ct).ConfigureAwait(false);
            }
            catch (CloudflareApiException ex) when (ShouldRetry(attempt, ex.Error))
            {
                var retryAfter = ex.Error switch
                {
                    CloudflareApiError.RateLimited r => r.RetryAfter,
                    _ => (TimeSpan?)null,
                };
                var delay = _rateLimiter.BackoffDelay(attempt, retryAfter);
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }
    }

    // Network failures are only worth retrying when Windows says the internet is
    // there (a blip); otherwise the retries just make the user wait.
    private bool ShouldRetry(int attempt, CloudflareApiError error)
        => _rateLimiter.ShouldRetry(attempt, error)
        && !(error is CloudflareApiError.NetworkUnavailable or CloudflareApiError.Timeout
             && _network.Current != Connectivity.Online);

    private async Task<HttpRequestMessage> BuildRequestAsync(
        HttpMethod method,
        string path,
        IReadOnlyList<(string Key, string Value)>? query,
        object? body,
        Type bodyType,
        CancellationToken ct)
    {
        var uri = Endpoints.BuildUri(path, query);
        var request = new HttpRequestMessage(method, uri);

        var token = await _tokenProvider(ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(token))
        {
            // W-13: a malformed token would make the header setter throw a bare
            // FormatException; surface it as a typed, localized error instead.
            if (!FlarePurge.Core.Auth.TokenFormat.IsWellFormed(token))
            {
                request.Dispose();
                throw new CloudflareApiException(new CloudflareApiError.InvalidTokenFormat());
            }
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (body is not null)
        {
            var json = JsonSerializer.Serialize(body, bodyType, JsonOptions);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return request;
    }

    private Task<ApiResponse<T>> SendAsync<T>(HttpRequestMessage request, CancellationToken ct)
        => SendCoreAsync(request, ReadSuccessAsync<T>, ct);

    private Task<T> SendRawAsync<T>(HttpRequestMessage request, CancellationToken ct)
        => SendCoreAsync(request, ReadRawAsync<T>, ct);

    private async Task<TOut> SendCoreAsync<TOut>(
        HttpRequestMessage request,
        Func<HttpResponseMessage, CancellationToken, Task<TOut>> readSuccess,
        CancellationToken ct)
    {
        // No network at all: fail now, without touching the network stack.
        if (_network.Current == Connectivity.Offline)
            throw new CloudflareApiException(new CloudflareApiError.NetworkUnavailable());

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw new CloudflareApiException(new CloudflareApiError.Cancelled());
        }
        catch (TaskCanceledException)
        {
            throw new CloudflareApiException(new CloudflareApiError.Timeout());
        }
        catch (HttpRequestException ex) when (IsCertError(ex))
        {
            throw new CloudflareApiException(new CloudflareApiError.CertificatePinningFailed());
        }
        catch (HttpRequestException ex) when (IsNetworkError(ex))
        {
            throw new CloudflareApiException(new CloudflareApiError.NetworkUnavailable());
        }
        catch (HttpRequestException ex)
        {
            throw new CloudflareApiException(new CloudflareApiError.Unknown(ex.Message));
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
                return await readSuccess(response, ct).ConfigureAwait(false);

            var error = await MapErrorAsync(response, request, ct).ConfigureAwait(false);
            if (error is CloudflareApiError.Forbidden && (int)response.StatusCode == 403)
                error = await ClarifyForbiddenAsync(request, error, ct).ConfigureAwait(false);
            throw new CloudflareApiException(error);
        }
    }

    private static async Task<ApiResponse<T>> ReadSuccessAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            await using var raw = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var stream = new LimitedReadStream(raw, MaxResponseBytes);
            var parsed = await JsonSerializer.DeserializeAsync<ApiResponse<T>>(stream, JsonOptions, ct).ConfigureAwait(false);
            if (parsed is null)
                throw new CloudflareApiException(new CloudflareApiError.Decoding("empty response body"));
            return parsed;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // IOException here means the body blew past MaxResponseBytes (N3);
            // treat an oversized body like any other undecodable payload.
            throw new CloudflareApiException(new CloudflareApiError.Decoding(ex.Message));
        }
    }

    private static async Task<T> ReadRawAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            await using var raw = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var stream = new LimitedReadStream(raw, MaxResponseBytes);
            var parsed = await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, ct).ConfigureAwait(false);
            if (parsed is null)
                throw new CloudflareApiException(new CloudflareApiError.Decoding("empty response body"));
            return parsed;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            throw new CloudflareApiException(new CloudflareApiError.Decoding(ex.Message));
        }
    }

    private static async Task<CloudflareApiError> MapErrorAsync(HttpResponseMessage response, HttpRequestMessage request, CancellationToken ct)
    {
        CfErrorEnvelope? envelope = null;
        try
        {
            await using var raw = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var stream = new LimitedReadStream(raw, MaxResponseBytes);
            envelope = await JsonSerializer.DeserializeAsync<CfErrorEnvelope>(stream, JsonOptions, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // Non-JSON or oversized error body (N3) — fall through with a null envelope.
        }

        var status = (int)response.StatusCode;
        // Cloudflare can report its purge rate limit as a 4xx with error code
        // 1134 ("Unable to purge, rate limit reached") instead of a 429; it is
        // the same condition, so map it to RateLimited and let callers wait.
        // https://developers.cloudflare.com/api/resources/cache/methods/purge/
        if (envelope?.FirstCode == PurgeRateLimitCode && status is >= 400 and < 500)
            return new CloudflareApiError.RateLimited(ParseRetryAfter(response.Headers.RetryAfter));

        return status switch
        {
            // Every 401 means Cloudflare did not accept the token: /user/tokens/verify
            // answers 1000 "Invalid API Token", a purge 10000 "Authentication error".
            // None of these codes says "expired" (10000 used to be shown as expired),
            // so they all get the same "invalid or revoked" message.
            401 => new CloudflareApiError.Unauthorized(TokenProblem.Invalid),
            403 => new CloudflareApiError.Forbidden(null),
            404 => new CloudflareApiError.NotFound(request.RequestUri?.AbsolutePath ?? "unknown"),
            429 => new CloudflareApiError.RateLimited(ParseRetryAfter(response.Headers.RetryAfter)),
            >= 500 and < 600 => new CloudflareApiError.ServerError(status, envelope?.FirstCode, envelope?.FirstMessage),
            _ => new CloudflareApiError.Unknown($"HTTP {status}: {envelope?.FirstMessage ?? response.ReasonPhrase ?? ""}"),
        };
    }

    /// <summary>Cloudflare error code for "Unable to purge, rate limit reached".</summary>
    internal const int PurgeRateLimitCode = 1134;

    /// <summary>
    /// A 403 is ambiguous. Cloudflare answers 403 with code 9109 both for a token
    /// it does not recognise ("Invalid access token": revoked, deleted, mistyped)
    /// and for a valid token without access to the resource ("Unauthorized to
    /// access requested resource"), and other 403s carry 10000 for a missing
    /// permission. So ask /user/tokens/verify with the same token, which only
    /// needs the token itself: a 401 there, or a token that is not active, means
    /// the token is the problem, not its permissions. If the check itself fails
    /// (network, odd answer) the original "permission" error stands.
    /// </summary>
    private async Task<CloudflareApiError> ClarifyForbiddenAsync(
        HttpRequestMessage failed, CloudflareApiError original, CancellationToken ct)
    {
        if (failed.Headers.Authorization is not { } auth) return original;
        if (failed.RequestUri is { } uri
            && uri.AbsolutePath.EndsWith(Endpoints.VerifyToken, StringComparison.Ordinal))
            return original;
        try
        {
            using var verify = new HttpRequestMessage(HttpMethod.Get, Endpoints.BuildUri(Endpoints.VerifyToken, null));
            verify.Headers.Authorization = auth;
            using var response = await _http.SendAsync(verify, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                return new CloudflareApiError.Unauthorized(TokenProblem.Invalid);
            if (!response.IsSuccessStatusCode) return original;
            var parsed = await ReadSuccessAsync<FlarePurge.Core.Models.TokenVerification>(response, ct).ConfigureAwait(false);
            return parsed.Result is { } result && TokenProblemFor(result.Status) is { } problem
                ? new CloudflareApiError.Unauthorized(problem)
                : original;
        }
        catch (Exception ex) when (ex is HttpRequestException or CloudflareApiException or OperationCanceledException or IOException)
        {
            if (ct.IsCancellationRequested) throw new CloudflareApiException(new CloudflareApiError.Cancelled());
            return original;
        }
    }

    /// <summary>
    /// What a token status from /user/tokens/verify means for the user: null when
    /// the token is active (or the status is unknown), so the error is about
    /// something else.
    /// </summary>
    internal static TokenProblem? TokenProblemFor(string? status) => status switch
    {
        "expired" => TokenProblem.Expired,
        "disabled" => TokenProblem.Revoked,
        _ => null,
    };

    internal static TimeSpan? ParseRetryAfter(RetryConditionHeaderValue? header)
    {
        if (header is null) return null;
        if (header.Delta is { } delta) return delta;
        if (header.Date is { } date)
        {
            var diff = date - DateTimeOffset.UtcNow;
            return diff > TimeSpan.Zero ? diff : TimeSpan.Zero;
        }
        return null;
    }

    internal static bool IsCertError(HttpRequestException ex)
        // Primary, locale-independent signals: the typed HttpRequestError (.NET 8+)
        // and the AuthenticationException the TLS stack raises on a pin/validation
        // failure. The message-sniffing below is a legacy fallback only — it breaks
        // under localized OS error strings, so it must not be the sole check (N5).
        => ex.HttpRequestError == HttpRequestError.SecureConnectionError
        || ex.InnerException is AuthenticationException
        || ex.Message.Contains("SSL", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("TLS", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("certificate", StringComparison.OrdinalIgnoreCase);

    private static bool IsNetworkError(HttpRequestException ex)
        => ex.InnerException is SocketException
        || ex.InnerException is IOException;
}
