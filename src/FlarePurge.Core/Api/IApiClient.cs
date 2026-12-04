using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace FlarePurge.Core.Api;

public interface IApiClient
{
    Task<ApiResponse<T>> GetAsync<T>(
        string path,
        IReadOnlyList<(string Key, string Value)>? query = null,
        CancellationToken ct = default);

    Task<ApiResponse<T>> PostAsync<TBody, T>(
        string path,
        TBody body,
        CancellationToken ct = default);

    /// <summary>
    /// Like <see cref="PostAsync{TBody, T}"/> but makes a single attempt: a
    /// rate-limit or transient error is thrown at once instead of being retried
    /// silently, so the caller can wait visibly (and let the user cancel).
    /// </summary>
    Task<ApiResponse<T>> PostOnceAsync<TBody, T>(
        string path,
        TBody body,
        CancellationToken ct = default)
        => PostAsync<TBody, T>(path, body, ct);

    /// <summary>
    /// Single-attempt POST whose response body is not wrapped in Cloudflare's
    /// v4 envelope (<c>success</c>/<c>result</c>), such as the GraphQL endpoint
    /// (<c>{"data":…,"errors":…}</c>). HTTP errors are mapped like every other call.
    /// </summary>
    Task<T> PostRawOnceAsync<TBody, T>(
        string path,
        TBody body,
        CancellationToken ct = default)
        => throw new System.NotSupportedException("This client does not send unwrapped requests.");
}
