using System.Text.RegularExpressions;

namespace FlarePurge.Core.Auth;

/// <summary>
/// Character-set check for a bearer token before it goes into an HTTP header
/// (audit W-13). A token pasted with a space or line break in the middle used to
/// make .NET throw <c>FormatException</c> while building the Authorization header —
/// not a <c>CloudflareApiException</c> — so the wizard showed no error at all.
/// The allowed set is RFC 6750's <c>b64token</c>, a superset of every Cloudflare
/// token format (letters, digits, <c>-</c>, <c>_</c>, ...). Callers trim first.
/// </summary>
public static partial class TokenFormat
{
    [GeneratedRegex(@"^[A-Za-z0-9\-._~+/]+=*\z", RegexOptions.CultureInvariant)]
    private static partial Regex B64Token();

    public static bool IsWellFormed(string? token)
        => !string.IsNullOrEmpty(token) && B64Token().IsMatch(token);
}
