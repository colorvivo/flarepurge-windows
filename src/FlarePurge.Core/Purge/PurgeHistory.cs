using System;

namespace FlarePurge.Core.Purge;

public enum PurgeKind
{
    Everything,
    Urls,
    Hosts,
    BulkFavorites,
    BulkAccount,
    /// <summary>Recorded by an edition module; <see cref="PurgeHistoryEntry.Description"/> says what it was.</summary>
    Other,
}

/// <summary>Where a purge was started from (shown in the history).</summary>
public enum PurgeSource
{
    /// <summary>The app's own screens.</summary>
    App,
    Tray,
    /// <summary>A <c>flarepurge://</c> link.</summary>
    DeepLink,
    /// <summary>The system's Share sheet.</summary>
    Share,
    /// <summary>The taskbar Jump List.</summary>
    JumpList,
}

public sealed record PurgeHistoryEntry(
    DateTimeOffset Timestamp,
    PurgeKind Kind,
    string ZoneOrAccount,
    int Count,
    bool Success,
    string? PurgeId,
    string? ErrorMessage,
    string? Description = null,
    PurgeSource Source = PurgeSource.App);
