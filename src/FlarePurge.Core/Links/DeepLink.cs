using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using FlarePurge.Core.Models;
using FlarePurge.Core.Purge;

namespace FlarePurge.Core.Links;

/// <summary>
/// A <c>flarepurge://</c> link, already validated. A link never purges by
/// itself: the app always shows a confirmation step first.
/// </summary>
public abstract record DeepLink
{
    private DeepLink() { }

    /// <summary>Where the link came from (only honoured for links the app passes
    /// to itself; links from the outside are always <see cref="PurgeSource.DeepLink"/>).</summary>
    public PurgeSource Source { get; init; } = PurgeSource.DeepLink;

    /// <summary><c>flarepurge://zone/{zoneId}</c>: open a zone.</summary>
    public sealed record OpenZone(string ZoneId) : DeepLink;

    /// <summary><c>flarepurge://purge?url=…[&amp;zone=…]</c>: open the selective purge of a URL, filled in.</summary>
    public sealed record PurgeUrl(string Url, string? ZoneId) : DeepLink;

    /// <summary>Any other well-formed route, for the edition module to handle.</summary>
    public sealed record Other(string Route, IReadOnlyList<string> Segments, IReadOnlyDictionary<string, string> Parameters) : DeepLink;
}

/// <summary>
/// Parses and builds <c>flarepurge://</c> links. Everything is checked: the
/// scheme, the total length, the route and parameter names, zone ids
/// (32 hexadecimal characters), URLs (absolute http/https with a host name,
/// no user name or password), the number of parameters and their lengths.
/// Anything else is rejected (null), never guessed.
/// </summary>
public static class DeepLinkParser
{
    public const string Scheme = "flarepurge";
    public const int MaxLinkLength = 4096;
    public const int MaxUrlLength = 2048;
    public const int MaxValueLength = 2048;
    public const int MaxParameters = 8;
    public const int MaxSegments = 4;
    public const int MaxSegmentLength = 64;

    /// <summary>Parameter that says where an internal link came from.</summary>
    public const string SourceParameter = "src";

    public static DeepLink? Parse(string? input, bool trustSource = false, bool allowDemoIds = false)
    {
        if (string.IsNullOrEmpty(input) || input.Length > MaxLinkLength) return null;
        foreach (var c in input)
            if (char.IsControl(c) || char.IsWhiteSpace(c)) return null;
        if (!input.StartsWith(Scheme + "://", StringComparison.OrdinalIgnoreCase)) return null;

        var rest = input[(Scheme.Length + 3)..];
        var fragment = rest.IndexOf('#');
        if (fragment >= 0) return null;
        var q = rest.IndexOf('?');
        var pathPart = q >= 0 ? rest[..q] : rest;
        var queryPart = q >= 0 ? rest[(q + 1)..] : string.Empty;

        var pieces = pathPart.Split('/');
        var route = pieces[0].ToLowerInvariant();
        if (!IsName(route, 32)) return null;
        var segments = new List<string>();
        for (var i = 1; i < pieces.Length; i++)
        {
            if (pieces[i].Length == 0 && i == pieces.Length - 1) break; // trailing slash
            var segment = Decode(pieces[i]);
            if (segment is null || !IsSegment(segment)) return null;
            segments.Add(segment);
        }
        if (segments.Count > MaxSegments) return null;

        var parameters = ParseQuery(queryPart);
        if (parameters is null) return null;

        var source = PurgeSource.DeepLink;
        if (parameters.Remove(SourceParameter, out var src))
        {
            if (trustSource && Enum.TryParse<PurgeSource>(src, ignoreCase: true, out var parsed)
                && Enum.IsDefined(parsed) && parsed != PurgeSource.App)
                source = parsed;
        }

        DeepLink? link = route switch
        {
            "zone" => ParseZone(segments, parameters, allowDemoIds),
            "purge" => ParsePurge(segments, parameters, allowDemoIds),
            _ => new DeepLink.Other(route, segments, parameters),
        };
        return link is null ? null : link with { Source = source };
    }

    private static DeepLink? ParseZone(List<string> segments, Dictionary<string, string> p, bool allowDemoIds)
    {
        string? id = segments.Count == 1 && p.Count == 0 ? segments[0]
            : segments.Count == 0 && p.Count == 1 && p.TryGetValue("id", out var v) ? v
            : null;
        return id is not null && IsZoneId(id, allowDemoIds) ? new DeepLink.OpenZone(id) : null;
    }

    private static DeepLink? ParsePurge(List<string> segments, Dictionary<string, string> p, bool allowDemoIds)
    {
        if (segments.Count != 0) return null;
        if (p.Keys.Any(k => k is not ("url" or "zone"))) return null;
        if (!p.TryGetValue("url", out var raw) || NormalizeUrl(raw) is not { } url) return null;
        string? zone = null;
        if (p.TryGetValue("zone", out var z))
        {
            if (!IsZoneId(z, allowDemoIds)) return null;
            zone = z;
        }
        return new DeepLink.PurgeUrl(url, zone);
    }

    /// <summary>A Cloudflare zone id: 32 lowercase hexadecimal characters
    /// (the built-in demo's ids, "zone-…", only when <paramref name="allowDemoIds"/>).</summary>
    public static bool IsZoneId(string? id, bool allowDemoIds = false)
    {
        if (id is null) return false;
        if (id.Length == 32 && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')) return true;
        return allowDemoIds && id.Length is > 5 and <= 40 && id.StartsWith("zone-", StringComparison.Ordinal)
               && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');
    }

    /// <summary>The URL when it is an absolute http(s) URL with a host name
    /// (at least one dot), no user info, no spaces and at most
    /// <see cref="MaxUrlLength"/> characters; otherwise null.</summary>
    public static string? NormalizeUrl(string? input)
    {
        var text = input?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > MaxUrlLength) return null;
        foreach (var c in text)
            if (char.IsControl(c) || char.IsWhiteSpace(c)) return null;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme is not ("http" or "https")) return null;
        if (uri.UserInfo.Length > 0) return null;
        if (uri.HostNameType is not UriHostNameType.Dns) return null;
        var host = ZoneLookup.NormalizeHost(uri.IdnHost);
        if (host is null || !host.Contains('.')) return null;
        return text;
    }

    /// <summary>Route and parameter names: lowercase letters, digits, '-' and '_', starting with a letter.</summary>
    private static bool IsName(string s, int max)
        => s.Length >= 1 && s.Length <= max && s[0] is >= 'a' and <= 'z'
           && s.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_');

    private static bool IsSegment(string s)
        => s.Length >= 1 && s.Length <= MaxSegmentLength
           && s.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or '.')
           && s is not ("." or "..");

    private static Dictionary<string, string>? ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (query.Length == 0) return result;
        foreach (var pair in query.Split('&'))
        {
            if (pair.Length == 0) return null;
            var eq = pair.IndexOf('=');
            if (eq <= 0) return null;
            var key = Decode(pair[..eq]);
            var value = Decode(pair[(eq + 1)..]);
            if (key is null || value is null || !IsName(key, 32)) return null;
            if (value.Length == 0 || value.Length > MaxValueLength) return null;
            if (value.Any(char.IsControl)) return null;
            if (!result.TryAdd(key, value)) return null; // duplicate parameter
            if (result.Count > MaxParameters + 1) return null; // + src
        }
        return result;
    }

    private static string? Decode(string s)
    {
        try
        {
            var decoded = Uri.UnescapeDataString(s.Replace('+', ' '));
            // A '%' left over means a broken escape.
            return decoded.Contains('%') && !s.Contains("%25", StringComparison.Ordinal) ? null : decoded;
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- builders

    public static string Zone(string zoneId, PurgeSource? source = null)
        => Build("zone", [zoneId], [], source);

    public static string Purge(string url, string? zoneId = null, PurgeSource? source = null)
    {
        var p = new List<(string, string)> { ("url", url) };
        if (zoneId is not null) p.Add(("zone", zoneId));
        return Build("purge", [], p, source);
    }

    /// <summary>A link for any route; segments and values are escaped.</summary>
    public static string Build(string route, IReadOnlyList<string> segments, IReadOnlyList<(string Key, string Value)> parameters, PurgeSource? source = null)
    {
        var sb = new StringBuilder(Scheme).Append("://").Append(route);
        foreach (var s in segments) sb.Append('/').Append(Uri.EscapeDataString(s));
        var all = parameters.ToList();
        if (source is { } src) all.Add((SourceParameter, src.ToString().ToLowerInvariant()));
        for (var i = 0; i < all.Count; i++)
        {
            sb.Append(i == 0 ? '?' : '&')
              .Append(Uri.EscapeDataString(all[i].Key)).Append('=')
              .Append(Uri.EscapeDataString(all[i].Value));
        }
        return sb.ToString();
    }

    /// <summary>"Open in Cloudflare": the zone's Caching › Configuration page
    /// in the dashboard, or the dashboard's home when the account is unknown.</summary>
    public static string DashboardCachingUrl(string? cloudflareAccountId, string zoneName)
    {
        var zone = ZoneLookup.NormalizeHost(zoneName);
        if (string.IsNullOrEmpty(cloudflareAccountId) || zone is null
            || !cloudflareAccountId.All(char.IsAsciiLetterOrDigit))
            return "https://dash.cloudflare.com/";
        return string.Create(CultureInfo.InvariantCulture,
            $"https://dash.cloudflare.com/{cloudflareAccountId}/{zone}/caching/configuration");
    }
}
