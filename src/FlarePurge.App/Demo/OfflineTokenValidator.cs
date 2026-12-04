#if DEBUG
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FlarePurge.Core.Api;
using FlarePurge.Core.Auth;
using FlarePurge.Core.Models;

namespace FlarePurge.App.Demo;

/// <summary>
/// Debug-only test hook for the VM: with <c>offline-validator.flag</c> in LocalState,
/// a non-demo Debug build accepts any well-formed token without calling Cloudflare
/// and stores it in the REAL token store (vault or DPAPI file). That lets the
/// sign-out (W-06), vault-persistence and DPAPI-migration (W-02) checks run with
/// fake tokens. Each token maps to its own synthetic Cloudflare account. Never
/// compiled into Release.
/// </summary>
internal sealed class OfflineTokenValidator : ITokenValidator
{
    public static bool IsRequested()
    {
        try
        {
            return File.Exists(Path.Combine(
                Windows.Storage.ApplicationData.Current.LocalFolder.Path, "offline-validator.flag"));
        }
        catch (Exception)
        {
            return false;
        }
    }

    public Task<TokenValidationResult> ValidateAsync(string token, CancellationToken ct = default)
    {
        if (!TokenFormat.IsWellFormed(token))
            return Task.FromException<TokenValidationResult>(
                new CloudflareApiException(new CloudflareApiError.InvalidTokenFormat()));
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)))[..32].ToLowerInvariant();
        return Task.FromResult(new TokenValidationResult(
            new TokenVerification("offline-" + id[..8], "active"),
            [new Account(id, "Offline " + id[..6], "standard")]));
    }
}
#endif
