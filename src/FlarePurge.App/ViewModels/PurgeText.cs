using System;
using FlarePurge.App.Localization;
using FlarePurge.Core.Purge;

namespace FlarePurge.App.ViewModels;

/// <summary>Screen text for purge waits and Development Mode time left.</summary>
internal static class PurgeText
{
    /// <summary>The countdown line for a wait, or null when <paramref name="progress"/> is not a wait.</summary>
    public static string? Waiting(PurgeProgress progress)
    {
        if (progress is not PurgeProgress.Waiting w) return null;
        var seconds = (int)Math.Ceiling(w.Remaining.TotalSeconds);
        return w.Total > 1
            ? L.Format("rateLimit_waitingRequestFmt", seconds, w.Request, w.Total)
            : L.Format("rateLimit_waitingFmt", seconds);
    }

    /// <summary>"2 h 10 min", "45 min" or "less than a minute".</summary>
    public static string Duration(TimeSpan left)
    {
        var minutes = (int)Math.Ceiling(left.TotalMinutes);
        if (left <= TimeSpan.Zero || left.TotalSeconds < 60) return L.S("duration_underMinute");
        return minutes >= 60
            ? L.Format("duration_hoursMinutesFmt", minutes / 60, minutes % 60)
            : L.Format("duration_minutesFmt", minutes);
    }
}
