using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace FlarePurge.Core.Auth;

public sealed record StoredAccount(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("cloudflare_account_id")] string? CloudflareAccountId,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("token_keychain_account")] string TokenKeychainAccount,
    [property: JsonPropertyName("added_at")] DateTimeOffset AddedAt,
    // Names of the Cloudflare accounts the token reaches, as Cloudflare reports
    // them (token check and zone list). Only for display; null when not known yet
    // (accounts saved by older versions until their zones are next fetched).
    [property: JsonPropertyName("cloudflare_account_names")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? CloudflareAccountNames = null);
