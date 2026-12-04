using System;
using System.Collections.Generic;
using System.Text;

namespace FlarePurge.Core.Api;

public static class Endpoints
{
    public static readonly Uri Base = new("https://api.cloudflare.com/client/v4/");

    public const string VerifyToken = "/user/tokens/verify";
    public const string Accounts = "/accounts";
    public const string Zones = "/zones";

    /// <summary>
    /// Cloudflare's GraphQL API (POST, not wrapped in the v4 envelope).
    /// https://developers.cloudflare.com/analytics/graphql-api/
    /// </summary>
    public const string GraphQL = "/graphql";

    public static string PurgeCache(string zoneId)
    {
        // The zone id is interpolated straight into the request path. It reaches
        // here from disk cache and server payloads, so reject anything outside the
        // URL-path-safe id charset — otherwise a crafted value (`../`, `/`, an
        // encoded separator, whitespace) could inject extra path segments (audit
        // N2). Cloudflare ids are 32 hex chars; this also accepts the shorter
        // placeholders used in tests.
        if (!IsPathSafeId(zoneId))
            throw new ArgumentException("Zone id contains characters that are not URL-path safe.", nameof(zoneId));
        return $"/zones/{zoneId}/purge_cache";
    }

    /// <summary>
    /// Path of a zone-level operation (<c>/zones/{zoneId}/{operation}</c>), for
    /// <see cref="Edition.IZoneRequestSender"/>. Both parts must be path-safe
    /// ids, so neither can add segments (same rule as <see cref="PurgeCache"/>).
    /// </summary>
    public static string ZoneOperation(string zoneId, string operation)
    {
        if (!IsPathSafeId(zoneId))
            throw new ArgumentException("Zone id contains characters that are not URL-path safe.", nameof(zoneId));
        if (!IsPathSafeId(operation))
            throw new ArgumentException("Operation contains characters that are not URL-path safe.", nameof(operation));
        return $"/zones/{zoneId}/{operation}";
    }

    /// <summary>
    /// Path of a zone-level resource to read: <c>/zones/{zoneId}</c> when
    /// <paramref name="subPath"/> is empty, otherwise <c>/zones/{zoneId}/{subPath}</c>
    /// where every '/'-separated segment must be a path-safe id (so nothing can
    /// climb out of the zone, add a query or an encoded separator).
    /// </summary>
    public static string ZoneResource(string zoneId, string? subPath)
    {
        if (!IsPathSafeId(zoneId))
            throw new ArgumentException("Zone id contains characters that are not URL-path safe.", nameof(zoneId));
        if (string.IsNullOrEmpty(subPath)) return $"/zones/{zoneId}";
        foreach (var segment in subPath.Split('/'))
        {
            if (!IsPathSafeId(segment))
                throw new ArgumentException("Sub-path contains a segment that is not URL-path safe.", nameof(subPath));
        }
        return $"/zones/{zoneId}/{subPath}";
    }

    /// <summary>True if <paramref name="id"/> is a non-empty run of ASCII
    /// letters, digits, hyphen or underscore — safe to interpolate into a path.</summary>
    public static bool IsPathSafeId(string? id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        foreach (var c in id)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'))
                return false;
        }
        return true;
    }

    public static Uri BuildUri(string path, IReadOnlyList<(string Key, string Value)>? query = null)
    {
        var builder = new UriBuilder(new Uri(Base, path.TrimStart('/')));
        if (query is { Count: > 0 })
        {
            var sb = new StringBuilder();
            foreach (var (k, v) in query)
            {
                if (sb.Length > 0) sb.Append('&');
                sb.Append(Uri.EscapeDataString(k)).Append('=').Append(Uri.EscapeDataString(v));
            }
            builder.Query = sb.ToString();
        }
        return builder.Uri;
    }
}
