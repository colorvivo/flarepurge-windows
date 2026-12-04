using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlarePurge.App.Localization;
using FlarePurge.Core.Api;
using FlarePurge.Core.Purge;
using FlarePurge.Core.Services;

namespace FlarePurge.App.ViewModels;

public sealed partial class ZoneDetailViewModel : ObservableObject
{
    private readonly ICacheService _cache;
    private readonly IPurgeHistoryStore _history;
    private CancellationTokenSource? _run;

    public ZoneDisplayItem Zone { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isPurging;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    private string _lastResult = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLastResultError))]
    [NotifyPropertyChangedFor(nameof(IsLastResultSuccess))]
    private bool _lastResultSuccess;

    /// <summary>Countdown shown while Cloudflare's rate limit makes the purge wait; empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWaiting))]
    private string _waitMessage = string.Empty;

    /// <summary>Development Mode line ("Development Mode on · 2 h 10 min left"), empty when off.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDevModeOn))]
    private string _devModeTitle = string.Empty;

    public ZoneDetailViewModel(ZoneDisplayItem zone, ICacheService cache, IPurgeHistoryStore history)
    {
        Zone = zone;
        _cache = cache;
        _history = history;
        RefreshDevMode();
    }

    public bool IsIdle => !IsPurging;
    public bool HasResult => !string.IsNullOrEmpty(LastResult);
    public bool IsLastResultSuccess => HasResult && LastResultSuccess;
    public bool IsLastResultError => HasResult && !LastResultSuccess;
    public bool IsWaiting => !string.IsNullOrEmpty(WaitMessage);
    public bool IsDevModeOn => !string.IsNullOrEmpty(DevModeTitle);

    /// <summary>Recomputes the time left (the view calls it on a timer).</summary>
    public void RefreshDevMode()
        => DevModeTitle = Zone.DevModeTimeLeft is { } left
            ? L.Format("devMode_titleFmt", PurgeText.Duration(left))
            : string.Empty;

    public void SetExternalResult(string message, bool success = true)
    {
        LastResultSuccess = success;
        LastResult = message;
    }

    [RelayCommand]
    private void CancelWait() => _run?.Cancel();

    [RelayCommand]
    private async Task PurgeEverythingAsync()
    {
        IsPurging = true;
        LastResult = string.Empty;
        using var run = new CancellationTokenSource();
        _run = run;
        // Reports are posted to the UI thread and can land after the purge ended.
        var progress = new Progress<PurgeProgress>(p =>
        {
            if (ReferenceEquals(_run, run)) WaitMessage = PurgeText.Waiting(p) ?? string.Empty;
        });
        try
        {
            var result = await _cache.PurgeEverythingAsync(Zone.Id, run.Token, progress).ConfigureAwait(true);
            _history.Record(new PurgeHistoryEntry(
                DateTimeOffset.Now, PurgeKind.Everything, Zone.Name, 1, true, result.Id, null));
            Success(L.Format("purge_queuedIdFmt", result.Id));
        }
        catch (CloudflareApiException ex) when (ex.Error is CloudflareApiError.Cancelled)
        {
            Fail(L.S("rateLimit_cancelled"));
        }
        catch (CloudflareApiException ex)
        {
            _history.Record(new PurgeHistoryEntry(
                DateTimeOffset.Now, PurgeKind.Everything, Zone.Name, 1, false, null, ex.Error.UserMessage));
            Fail(ex.Error.UserMessage);
        }
        finally
        {
            _run = null;
            WaitMessage = string.Empty;
            IsPurging = false;
        }
    }

    private void Success(string message)
    {
        LastResultSuccess = true;
        LastResult = message;
    }

    private void Fail(string message)
    {
        LastResultSuccess = false;
        LastResult = message;
    }
}
