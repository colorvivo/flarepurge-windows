using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace FlarePurge.Core.Models;

[JsonConverter(typeof(ZoneJsonConverter))]
public sealed record Zone(
    string Id,
    string Name,
    string Status,
    IReadOnlyList<string>? NameServers,
    string? AccountId,
    string? AccountName,
    string? PlanName,
    DateTimeOffset? CreatedOn,
    int DevelopmentModeSeconds = 0)
{
    public bool IsActive => Status == "active";

    /// <summary>
    /// Cloudflare's <c>development_mode</c>: seconds until Development Mode
    /// ends when positive; negative (seconds since it last ended) or 0 (never
    /// used) means it is off. While it is on the cache is bypassed, so a purge
    /// changes nothing visible until it ends (it switches off after 3 hours).
    /// https://developers.cloudflare.com/api/resources/zones/
    /// https://developers.cloudflare.com/cache/reference/development-mode/
    /// </summary>
    public bool IsDevelopmentModeOn => DevelopmentModeSeconds > 0;
}
