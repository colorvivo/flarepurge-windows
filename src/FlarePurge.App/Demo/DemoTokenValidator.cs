using System.Threading;
using System.Threading.Tasks;
using FlarePurge.Core.Api;
using FlarePurge.Core.Auth;
using FlarePurge.Core.Models;

namespace FlarePurge.App.Demo;

// Demo mode has no HttpClient: the wizard used to fail to resolve its view-model.
// Same format check as the real path (W-13), then canned demo accounts.
internal sealed class DemoTokenValidator : ITokenValidator
{
    public Task<TokenValidationResult> ValidateAsync(string token, CancellationToken ct = default)
    {
        if (!TokenFormat.IsWellFormed(token))
            return Task.FromException<TokenValidationResult>(
                new CloudflareApiException(new CloudflareApiError.InvalidTokenFormat()));
        return Task.FromResult(new TokenValidationResult(
            new TokenVerification("demo-token-id", "active"), DemoData.Accounts));
    }
}
