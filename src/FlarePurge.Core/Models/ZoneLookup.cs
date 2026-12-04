using System;
using System.Collections.Generic;
using System.Globalization;

namespace FlarePurge.Core.Models;

/// <summary>What a pasted URL or host name was read as.</summary>
/// <param name="Host">ASCII (punycode), lower case, without port or trailing dot.</param>
/// <param name="Url">The URL to purge, when the input was a URL (scheme or path); otherwise null.</param>
public sealed record PastedAddress(string Host, string? Url);

/// <summary>
/// Finds the zone a URL belongs to, locally (no API calls): the zone whose
/// name equals the host or one of its parent domains, the longest match
/// winning (<c>shop.example.co.uk</c> before <c>example.co.uk</c>).
/// Handles internationalized names (Unicode or punycode), ports, a trailing
/// dot and case.
/// </summary>
public static class ZoneLookup
{
    private static readonly IdnMapping Idn = new() { AllowUnassigned = false, UseStd3AsciiRules = false };

    /// <summary>
    /// Reads <paramref name="input"/> as a URL (<c>https://www.example.com/a</c>,
    /// <c>www.example.com/a</c>) or a bare host name with at least one dot
    /// (<c>www.example.com</c>). Returns null for anything else (plain search
    /// words, IP addresses, text with spaces).
    /// </summary>
    public static PastedAddress? Parse(string? input)
    {
        var text = input?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 2048) return null;
        foreach (var c in text)
            if (char.IsWhiteSpace(c)) return null;

        var hasScheme = text.Contains("://", StringComparison.Ordinal);
        var candidate = hasScheme ? text : "https://" + text;
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme is not ("http" or "https")) return null;
        if (uri.UserInfo.Length > 0) return null; // an e-mail address, not a URL
        if (uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.Unknown)) return null;

        var host = NormalizeHost(uri.IdnHost);
        if (host is null || !host.Contains('.')) return null;

        var looksLikeUrl = hasScheme || uri.AbsolutePath.Length > 1 || uri.Query.Length > 0 || !uri.IsDefaultPort;
        string? url = null;
        if (looksLikeUrl)
        {
            // What Cloudflare is asked to purge: the URL as typed, with a scheme.
            url = hasScheme ? text : uri.GetLeftPart(UriPartial.Scheme) + text;
        }
        return new PastedAddress(host, url);
    }

    /// <summary>ASCII, lower case, no trailing dot; null when it is not a valid host name.</summary>
    public static string? NormalizeHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        var h = host.Trim().TrimEnd('.');
        if (h.Length == 0 || h.Length > 253) return null;
        try
        {
            h = Idn.GetAscii(h);
        }
        catch (ArgumentException)
        {
            return null;
        }
        return h.ToLowerInvariant();
    }

    /// <summary>
    /// The zone among <paramref name="zones"/> that <paramref name="host"/>
    /// belongs to, or default. On equal names the first one listed wins, so
    /// callers list the active account's zones first.
    /// </summary>
    public static T? Match<T>(string host, IEnumerable<T> zones, Func<T, string> zoneName)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(zones);
        ArgumentNullException.ThrowIfNull(zoneName);
        var target = NormalizeHost(host);
        if (target is null) return null;

        T? best = null;
        var bestLength = 0;
        foreach (var zone in zones)
        {
            var name = NormalizeHost(zoneName(zone));
            if (name is null || name.Length <= bestLength) continue;
            if (IsSameOrSubdomain(target, name))
            {
                best = zone;
                bestLength = name.Length;
            }
        }
        return best;
    }

    /// <summary>True when <paramref name="host"/> is <paramref name="zone"/> or a subdomain of it (both normalized).</summary>
    public static bool IsSameOrSubdomain(string host, string zone)
        => host.Length == zone.Length
            ? string.Equals(host, zone, StringComparison.Ordinal)
            : host.Length > zone.Length
              && host.EndsWith(zone, StringComparison.Ordinal)
              && host[host.Length - zone.Length - 1] == '.';
}
