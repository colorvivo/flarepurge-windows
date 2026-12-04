using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace FlarePurge.Core.Auth;

/// <summary>
/// Validates a token the user has just pasted, before anything is stored
/// (format check first, then /user/tokens/verify + account list).
/// </summary>
public interface ITokenValidator
{
    Task<TokenValidationResult> ValidateAsync(string token, CancellationToken ct = default);
}

/// <summary>Production validator: <see cref="TokenVerifier"/> over the pinned HttpClient.</summary>
public sealed class HttpTokenValidator(HttpClient http, FlarePurge.Core.Net.INetworkStatus? network = null) : ITokenValidator
{
    public Task<TokenValidationResult> ValidateAsync(string token, CancellationToken ct = default)
        => TokenVerifier.ValidateAndFetchAsync(http, token, ct, network);
}
