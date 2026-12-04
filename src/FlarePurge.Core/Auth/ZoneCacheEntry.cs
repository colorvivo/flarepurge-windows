using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using FlarePurge.Core.Models;

namespace FlarePurge.Core.Auth;

public sealed record CachedZone(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("name_servers")] IReadOnlyList<string>? NameServers,
    [property: JsonPropertyName("account_id")] string? AccountId,
    [property: JsonPropertyName("account_name")] string? AccountName,
    [property: JsonPropertyName("plan_name")] string? PlanName,
    [property: JsonPropertyName("created_on")] DateTimeOffset? CreatedOn,
    [property: JsonPropertyName("development_mode_ends_at")] DateTimeOffset? DevelopmentModeEndsAt = null)
{
    /// <param name="z">The zone as fetched.</param>
    /// <param name="fetchedAt">When it was fetched: Development Mode is stored as its end time.</param>
    public static CachedZone FromFetched(Zone z, DateTimeOffset fetchedAt)
        => new(z.Id, z.Name, z.Status, z.NameServers, z.AccountId, z.AccountName, z.PlanName, z.CreatedOn,
            z.IsDevelopmentModeOn ? fetchedAt.AddSeconds(z.DevelopmentModeSeconds) : null);

    public static CachedZone From(Zone z) => FromFetched(z, DateTimeOffset.UtcNow);

    /// <param name="now">Development Mode's time left is counted from here.</param>
    public Zone ToZone(DateTimeOffset now)
        => new(Id, Name, Status, NameServers, AccountId, AccountName, PlanName, CreatedOn,
            DevelopmentModeEndsAt is { } end && end > now
                ? (int)Math.Min(int.MaxValue, Math.Ceiling((end - now).TotalSeconds))
                : 0);

    public Zone ToZone() => ToZone(DateTimeOffset.UtcNow);
}

public sealed record ZoneCacheEntry(
    [property: JsonPropertyName("account_id")] string AccountId,
    [property: JsonPropertyName("fetched_at")] DateTimeOffset FetchedAt,
    [property: JsonPropertyName("zones")] IReadOnlyList<CachedZone> Zones);

public sealed record ZoneCacheData(
    [property: JsonPropertyName("entries")] IReadOnlyList<ZoneCacheEntry> Entries);
