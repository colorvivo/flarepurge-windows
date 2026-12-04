using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlarePurge.App.Localization;
using FlarePurge.Core.Api;
using FlarePurge.Core.Auth;
using FlarePurge.Core.Models;
using FlarePurge.Core.Purge;
using FlarePurge.Core.Services;

namespace FlarePurge.App.ViewModels;

public sealed partial class ZoneListViewModel : ObservableObject
{
    private readonly IZoneService _zones;
    private readonly ICacheService _cache;
    private readonly IAccountStore _store;
    private readonly IPurgeHistoryStore _history;
    private readonly IZoneCacheStore _zoneCache;

    public static string AllAccountsFilter => L.S("allAccounts_filter");

    private readonly List<ZoneDisplayItem> _allZones = new();

    public ObservableCollection<ZoneDisplayItem> Zones { get; } = new();
    public ObservableCollection<ZoneGroup> ZonesGrouped { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(HasZones))]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(IsSearchEmpty))]
    [NotifyPropertyChangedFor(nameof(ShowRetry))]
    [NotifyPropertyChangedFor(nameof(ShowReauth))]
    [NotifyPropertyChangedFor(nameof(ShowSearchBox))]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasZones))]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(IsSearchEmpty))]
    [NotifyPropertyChangedFor(nameof(ShowSearchBox))]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRetry))]
    [NotifyPropertyChangedFor(nameof(ShowReauth))]
    private bool _isSessionInvalid;

    [ObservableProperty]
    private string _accountLabel = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(IsSearchEmpty))]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _selectedAccountFilter = L.S("allAccounts_filter");

    [ObservableProperty]
    private IReadOnlyList<string> _availableAccountFilters = new[] { L.S("allAccounts_filter") };

    [ObservableProperty]
    private bool _showAccountFilter;

    [ObservableProperty]
    private bool _useGroupedView;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastUpdated))]
    private DateTimeOffset? _lastUpdatedAt;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastUpdatedLabel))]
    private bool _isFromCache;

    public bool HasLastUpdated => LastUpdatedAt.HasValue;

    public string LastUpdatedLabel
    {
        get
        {
            if (LastUpdatedAt is not { } t) return string.Empty;
            return L.Format("zones_updatedRelative", RelativeTime(t));
        }
    }

    private static string RelativeTime(DateTimeOffset when)
    {
        var delta = DateTimeOffset.UtcNow - when.ToUniversalTime();
        if (delta.TotalSeconds < 30) return L.S("time_justNow");
        if (delta.TotalMinutes < 1) return L.Format("time_secondsAgo", (int)delta.TotalSeconds);
        if (delta.TotalMinutes < 60) return L.Format("time_minutesAgo", (int)delta.TotalMinutes);
        if (delta.TotalHours < 24) return L.Format("time_hoursAgo", (int)delta.TotalHours);
        return L.Format("time_daysAgo", (int)delta.TotalDays);
    }

    public bool HasError => !string.IsNullOrEmpty(StatusMessage);
    public bool HasZones => !IsLoading && Zones.Count > 0;
    public bool IsEmpty =>
        !IsLoading && !HasError && _allZones.Count == 0 && string.IsNullOrEmpty(SearchText);
    public bool IsSearchEmpty =>
        !IsLoading && !HasError && _allZones.Count > 0 && Zones.Count == 0 && !string.IsNullOrEmpty(SearchText)
        && PastedMatch is null && !HasPastedNoMatch;
    public bool ShowSearchBox => !IsLoading && !HasError && _allZones.Count > 0;
    public bool ShowRetry => HasError && !IsSessionInvalid;
    public bool ShowReauth => HasError && IsSessionInvalid;
    public bool HasFavorites => _allZones.Any(z => z.IsFavorite);
    public int FavoriteCount => _allZones.Count(z => z.IsFavorite);

    public bool HasAccountFilterActive =>
        ShowAccountFilter
        && !string.IsNullOrEmpty(SelectedAccountFilter)
        && !string.Equals(SelectedAccountFilter, AllAccountsFilter, StringComparison.Ordinal);

    public int AccountFilterZoneCount => HasAccountFilterActive
        ? CountZonesInCfAccount(SelectedAccountFilter)
        : 0;

    public event EventHandler<ZoneDisplayItem>? ZoneSelected;
    /// <summary>R1: open this zone and start a selective purge of this URL.</summary>
    public event EventHandler<SelectivePurgeRequest>? SelectivePurgeRequested;
    public event EventHandler? AboutRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler? AddAccountRequested;
    /// <summary>The stored details of an account (its Cloudflare names) changed.</summary>
    public event EventHandler? AccountDetailsChanged;

    public IReadOnlyList<StoredAccount> Accounts => _store.LoadAccounts();
    public string? ActiveAccountId => _store.GetActiveAccountId();

    public ZoneListViewModel(IZoneService zones, ICacheService cache, IAccountStore store, IPurgeHistoryStore history, IZoneCacheStore zoneCache)
    {
        _zones = zones;
        _cache = cache;
        _store = store;
        _history = history;
        _zoneCache = zoneCache;

        RefreshActiveAccountLabel();
    }

    private void RefreshActiveAccountLabel()
    {
        var activeId = _store.GetActiveAccountId();
        if (activeId is null) { AccountLabel = string.Empty; return; }
        var account = _store.LoadAccounts().FirstOrDefault(a => a.Id == activeId);
        AccountLabel = account?.Label ?? "Cloudflare";
    }

    public async Task SwitchAccountAsync(StoredAccount account)
    {
        _otherAccountZones = null;
        if (account is null) return;
        if (account.Id == _store.GetActiveAccountId()) return;
        _store.SetActiveAccountId(account.Id);
        RefreshActiveAccountLabel();
        await LoadCommand.ExecuteAsync(null).ConfigureAwait(true);
    }

    public void RequestAddAccount() => AddAccountRequested?.Invoke(this, EventArgs.Empty);

    public void SelectZone(ZoneDisplayItem zone) => ZoneSelected?.Invoke(this, zone);

    /// <summary>A zone of the active account's current list, by id.</summary>
    public ZoneDisplayItem? FindZone(string zoneId)
        => _allZones.FirstOrDefault(z => string.Equals(z.Id, zoneId, StringComparison.Ordinal));

    public ZoneDisplayItem? GetFavoriteByIndex(int oneBasedIndex)
    {
        if (oneBasedIndex < 1) return null;
        // Numbered in the stored order, the same order as the tray menu (it used
        // to be alphabetical here and insertion order in the tray).
        var byId = _allZones.Where(z => z.IsFavorite).ToDictionary(z => z.Id, StringComparer.Ordinal);
        return FavoritesEditor.OrderedIds(_store.GetFavorites())
            .Where(byId.ContainsKey)
            .Select(id => byId[id])
            .Skip(oneBasedIndex - 1)
            .FirstOrDefault();
    }

    public Task<PurgeOutcome> PurgeEverythingAsync(
        string zoneId, CancellationToken ct = default, IProgress<PurgeProgress>? waits = null)
    {
        // Resolve the display name here, on the caller's thread. The bulk path
        // must NOT re-read _allZones from its parallel workers (see PurgeManyAsync).
        var zoneName = _allZones.FirstOrDefault(z => z.Id == zoneId)?.Name ?? zoneId;
        return PurgeZoneAsync(zoneId, zoneName, ct, waits);
    }

    private async Task<PurgeOutcome> PurgeZoneAsync(
        string zoneId, string zoneName, CancellationToken ct = default, IProgress<PurgeProgress>? waits = null)
    {
        try
        {
            // F6: a rate limit makes this wait (reported through waits) instead of failing.
            var result = await _cache.PurgeEverythingAsync(zoneId, ct, waits).ConfigureAwait(true);
            _history.Record(new PurgeHistoryEntry(
                DateTimeOffset.Now, PurgeKind.Everything, zoneName, 1, true, result.Id, null));
            return PurgeOutcome.Ok(result.Id);
        }
        catch (CloudflareApiException ex)
        {
            // A cancelled request surfaces as CloudflareApiError.Cancelled (mapped in
            // ApiClient), so C2 cancellation flows through this typed path too.
            var cancelled = ex.Error is CloudflareApiError.Cancelled;
            if (!cancelled)
            {
                _history.Record(new PurgeHistoryEntry(
                    DateTimeOffset.Now, PurgeKind.Everything, zoneName, 1, false, null, ex.Error.UserMessage));
            }
            return PurgeOutcome.Failure(ex.Error.UserMessage, cancelled);
        }
    }

    public async Task<BulkPurgeSummary> PurgeAllFavoritesAsync(
        CancellationToken ct = default, IProgress<int>? progress = null, IProgress<PurgeProgress>? waits = null)
    {
        var summary = await PurgeManyAsync(_allZones.Where(z => z.IsFavorite).ToArray(), ct, progress, waits).ConfigureAwait(true);
        RecordBulkSummary(PurgeKind.BulkFavorites, L.S("history_bulkFavsLabel"), summary);
        return summary;
    }

    public async Task<BulkPurgeSummary> PurgeAllInCfAccountAsync(
        string cfAccountName, CancellationToken ct = default, IProgress<int>? progress = null, IProgress<PurgeProgress>? waits = null)
    {
        var zones = _allZones
            .Where(z => string.Equals(z.AccountName, cfAccountName, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var summary = await PurgeManyAsync(zones, ct, progress, waits).ConfigureAwait(true);
        RecordBulkSummary(PurgeKind.BulkAccount, cfAccountName, summary);
        return summary;
    }

    private void RecordBulkSummary(PurgeKind kind, string label, BulkPurgeSummary summary)
    {
        if (summary.Requested == 0) return;
        var errorMessage = summary.IsFullSuccess
            ? null
            : summary.WasCancelled
                ? L.Format("bulk_summaryCancelledFmt", summary.Purged, summary.Failed, summary.NotSent)
                : L.Format("bulk_summaryFailuresFmt", summary.Failed, summary.Requested);
        _history.Record(new PurgeHistoryEntry(
            DateTimeOffset.Now, kind, label, summary.Requested, summary.IsFullSuccess, null, errorMessage));
    }

    public int CountZonesInCfAccount(string cfAccountName)
        => _allZones.Count(z => string.Equals(z.AccountName, cfAccountName, StringComparison.OrdinalIgnoreCase));

    private async Task<BulkPurgeSummary> PurgeManyAsync(
        IReadOnlyCollection<ZoneDisplayItem> zones, CancellationToken ct = default,
        IProgress<int>? progress = null, IProgress<PurgeProgress>? waits = null)
    {
        if (zones.Count == 0) return BulkPurgeSummary.Empty;

        var outcomes = new ConcurrentBag<BulkPurgeItem>();
        var done = 0;
        try
        {
            await Parallel.ForEachAsync(
                zones,
                new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
                async (zone, token) =>
                {
                    // Use the snapshot's name; never read _allZones here (the UI thread
                    // may be mutating it via a concurrent silent refresh → crash).
                    var outcome = await PurgeZoneAsync(zone.Id, zone.Name, token, waits).ConfigureAwait(false);
                    outcomes.Add(new BulkPurgeItem(zone.Name, outcome.Success, outcome.Cancelled, outcome.Message));
                    progress?.Report(Interlocked.Increment(ref done));
                }).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // C2: the user cancelled. Zones never scheduled count as "not sent".
        }

        return BulkPurgeSummary.From(zones.Count, outcomes);
    }

    [RelayCommand]
    private Task LoadAsync() => LoadInternalAsync(forceNetwork: false);

    [RelayCommand]
    private Task RefreshAsync() => LoadInternalAsync(forceNetwork: true);

    private async Task LoadInternalAsync(bool forceNetwork)
    {
        _otherAccountZones = null;
        var activeId = _store.GetActiveAccountId();
        // P-3: the zone cache is a JSON file that grows with the zone count; read
        // and parse it off the UI thread (the store is lock-protected).
        var cached = !forceNetwork && activeId is not null
            ? await Task.Run(() => _zoneCache.Get(activeId)).ConfigureAwait(true)
            : null;

        StatusMessage = string.Empty;
        IsSessionInvalid = false;

        if (cached is not null)
        {
            // Hydrate instantly from cache, then refresh silently in the background.
            ApplyZones(cached.Zones.Select(c => c.ToZone()).ToArray());
            LastUpdatedAt = cached.FetchedAt;
            IsFromCache = true;
            OnPropertyChanged(nameof(LastUpdatedLabel));

            _ = FetchAndApplyAsync(activeId, silent: true);
            return;
        }

        IsLoading = true;
        _allZones.Clear();
        Zones.Clear();
        ZonesGrouped.Clear();
        SetAccountFilters(new[] { AllAccountsFilter });
        ShowAccountFilter = false;
        UseGroupedView = false;
        OnPropertyChanged(nameof(HasZones));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsSearchEmpty));
        OnPropertyChanged(nameof(ShowSearchBox));

        await FetchAndApplyAsync(activeId, silent: false).ConfigureAwait(true);
    }

    private async Task FetchAndApplyAsync(string? activeId, bool silent)
    {
        try
        {
            var zones = await _zones.FetchAllZonesAsync().ConfigureAwait(true);

            // The active account may have changed while this fetch was in flight.
            // The Bearer token is resolved per-request from whatever account is
            // active NOW, so these zones may belong to a different account than the
            // one we started for. If so, drop the result — never paint it or, worse,
            // cache it under `activeId` (which would poison that account's cache with
            // another account's zones). The now-active account's own load repaints.
            if (activeId != _store.GetActiveAccountId()) return;

            // A complete fetch is the only proof a zone is gone: drop this
            // account's favourites for zones that no longer exist, so they stop
            // counting in "Purge N favourites" and failing in the tray.
            if (activeId is not null)
                _store.UpdateFavorites(f => FavoritesEditor.PruneMissing(f, activeId, zones.Select(z => z.Id)));

            // U-9: remember which Cloudflare account(s) this token reaches, for
            // the sidebar. Also fills it in for accounts saved by older versions.
            if (activeId is not null)
            {
                var updated = AccountDetails.WithNames(_store.LoadAccounts(), activeId, AccountDetails.NamesFrom(zones));
                if (updated is not null)
                {
                    _store.SaveAccounts(updated);
                    AccountDetailsChanged?.Invoke(this, EventArgs.Empty);
                }
            }

            ApplyZones(zones);
            LastUpdatedAt = DateTimeOffset.UtcNow;
            IsFromCache = false;
            OnPropertyChanged(nameof(LastUpdatedLabel));
            if (activeId is not null)
            {
                var owner = activeId;
                _ = Task.Run(() => { try { _zoneCache.Save(owner, zones); } catch { /* cache is best-effort */ } });
            }
        }
        catch (CloudflareApiException ex)
        {
            if (silent)
            {
                // Paridad Apple: conservar el cache visible para todo error (incluso
                // 401/403) y dejar que el usuario pida refresh manual si sospecha algo.
                // Swallow; no state change. `ErrorDisplay.log` equivalent: we trace
                // to the crash log sink but don't touch the UI.
                System.Diagnostics.Debug.WriteLine($"[ZoneList] silent refresh error (swallowed): {ex.Error.UserMessage}");
            }
            else
            {
                StatusMessage = ex.Error.UserMessage;
                IsSessionInvalid = ex.Error is CloudflareApiError.Unauthorized or CloudflareApiError.Forbidden;
            }
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(HasZones));
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(IsSearchEmpty));
            OnPropertyChanged(nameof(ShowSearchBox));
            OnPropertyChanged(nameof(HasFavorites));
            OnPropertyChanged(nameof(FavoriteCount));
        }
    }

    private void ApplyZones(IReadOnlyList<Zone> zones)
    {
        // Paridad Apple: saltar la reasignación cuando el payload entrante es
        // equivalente al actual evita recrear ListView items en cada silent
        // refresh (que dispara selection-lost + flicker + pierde scroll).
        var favoriteIds = _store.GetFavorites().Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        if (ZoneContentEquals(_allZones, zones))
        {
            // Same zones, but the favourites may have changed since (sign-out of
            // another account, a pruned zone): re-sync the stars in place.
            foreach (var z in _allZones) z.IsFavorite = favoriteIds.Contains(z.Id);
            // Development Mode is not part of the comparison: refresh its end time in place.
            var byId = new Dictionary<string, Zone>(StringComparer.Ordinal);
            foreach (var fresh in zones) byId.TryAdd(fresh.Id, fresh);
            var now = DateTimeOffset.UtcNow;
            foreach (var z in _allZones)
            {
                if (!byId.TryGetValue(z.Id, out var fresh)) continue;
                var end = ZoneDisplayItem.DevModeEnd(fresh, now);
                // Ignore a few seconds of drift between two answers.
                if ((end is null) != (z.DevModeEndsAt is null)
                    || (end is { } e && z.DevModeEndsAt is { } old && Math.Abs((e - old).TotalSeconds) > 30))
                {
                    z.DevModeEndsAt = end;
                }
            }
            OnPropertyChanged(nameof(HasFavorites));
            OnPropertyChanged(nameof(FavoriteCount));
            return;
        }
        _allZones.Clear();
        foreach (var zone in zones)
            _allZones.Add(ZoneDisplayItem.FromZone(zone, favoriteIds.Contains(zone.Id)));

        var cfAccounts = _allZones
            .Select(z => z.AccountName)
            .Where(n => !string.IsNullOrEmpty(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .Cast<string>()
            .ToArray();

        UseGroupedView = cfAccounts.Length > 1;
        ShowAccountFilter = cfAccounts.Length > 1;
        SetAccountFilters(new[] { AllAccountsFilter }.Concat(cfAccounts).ToArray());

        RefreshFilter();
    }

    private static bool ZoneContentEquals(IReadOnlyList<ZoneDisplayItem> current, IReadOnlyList<Zone> incoming)
    {
        if (current.Count != incoming.Count) return false;

        // Compare ordered by Id so the check is stable against server ordering.
        var currentById = current.OrderBy(z => z.Id, StringComparer.Ordinal).ToArray();
        var incomingById = incoming.OrderBy(z => z.Id, StringComparer.Ordinal).ToArray();

        for (int i = 0; i < currentById.Length; i++)
        {
            var a = currentById[i];
            var b = incomingById[i];
            if (!string.Equals(a.Id, b.Id, StringComparison.Ordinal)) return false;
            if (!string.Equals(a.Name, b.Name, StringComparison.Ordinal)) return false;
            if (!string.Equals(a.Status, b.Status, StringComparison.Ordinal)) return false;
            if (!string.Equals(a.Plan, b.PlanName, StringComparison.Ordinal)) return false;
            if (!string.Equals(a.AccountName, b.AccountName, StringComparison.Ordinal)) return false;
            if (a.CreatedOn != b.CreatedOn) return false;
            if (!NameServersEqual(a.NameServers, b.NameServers)) return false;
        }
        return true;
    }

    private static bool NameServersEqual(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
    {
        if (a is null && b is null) return true;
        if (a is null || b is null) return false;
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (!string.Equals(a[i], b[i], StringComparison.Ordinal)) return false;
        return true;
    }

    // ── R1: paste a URL, find its zone (local only, no API calls) ─────────────

    /// <summary>The zone a pasted URL or host belongs to (in any signed-in account), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PastedMatchText))]
    [NotifyPropertyChangedFor(nameof(CanPurgePastedUrl))]
    [NotifyPropertyChangedFor(nameof(HasPastedMatch))]
    [NotifyPropertyChangedFor(nameof(HasPastedBanner))]
    [NotifyPropertyChangedFor(nameof(PastedBannerText))]
    [NotifyPropertyChangedFor(nameof(IsSearchEmpty))]
    private PastedZoneMatch? _pastedMatch;

    /// <summary>"No zone in your accounts matches …" for a pasted URL, else empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPastedNoMatch))]
    [NotifyPropertyChangedFor(nameof(HasPastedBanner))]
    [NotifyPropertyChangedFor(nameof(PastedBannerText))]
    [NotifyPropertyChangedFor(nameof(IsSearchEmpty))]
    private string _pastedNoMatchText = string.Empty;

    public bool HasPastedNoMatch => !string.IsNullOrEmpty(PastedNoMatchText);
    public bool HasPastedMatch => PastedMatch is not null;
    public bool HasPastedBanner => HasPastedMatch || HasPastedNoMatch;
    public string PastedBannerText => HasPastedMatch ? PastedMatchText : PastedNoMatchText;

    public string PastedMatchText => PastedMatch is not { } m
        ? string.Empty
        : m.OtherAccount is { } acc
            ? L.Format("zoneList_urlMatchOtherAccountFmt", m.Address.Host, m.ZoneName, acc.Label)
            : L.Format("zoneList_urlMatchFmt", m.Address.Host, m.ZoneName);

    public bool CanPurgePastedUrl => PastedMatch?.Address.Url is not null;

    private List<ZoneCandidate>? _otherAccountZones;

    private sealed record ZoneCandidate(string Id, string Name, StoredAccount? Account);

    // Zones of the other signed-in accounts, from their last saved zone list.
    private List<ZoneCandidate> OtherAccountZones()
    {
        if (_otherAccountZones is { } known) return known;
        var activeId = _store.GetActiveAccountId();
        var list = new List<ZoneCandidate>();
        foreach (var account in _store.LoadAccounts())
        {
            if (string.Equals(account.Id, activeId, StringComparison.Ordinal)) continue;
            ZoneCacheEntry? entry;
            try { entry = _zoneCache.Get(account.Id); }
            catch { entry = null; /* the cache is best-effort */ }
            if (entry?.Zones is null) continue;
            foreach (var z in entry.Zones) list.Add(new ZoneCandidate(z.Id, z.Name, account));
        }
        return _otherAccountZones = list;
    }

    private void UpdatePastedMatch()
    {
        var address = ZoneLookup.Parse(SearchText);
        if (address is null)
        {
            PastedMatch = null;
            PastedNoMatchText = string.Empty;
            return;
        }

        // The active account's zones first: on equal names they win.
        var candidates = _allZones.Select(z => new ZoneCandidate(z.Id, z.Name, null))
            .Concat(OtherAccountZones())
            .ToList();
        var best = ZoneLookup.Match(address.Host, candidates, c => c.Name);
        if (best is null)
        {
            PastedMatch = null;
            // A bare word with a dot may still be a name filter ("example.co"): only a URL says "no zone".
            PastedNoMatchText = address.Url is not null ? L.Format("zoneList_urlNoMatchFmt", address.Host) : string.Empty;
            return;
        }

        PastedNoMatchText = string.Empty;
        // A bare host that is exactly a zone of this account is an ordinary filter.
        var plainLocal = address.Url is null && best.Account is null
            && string.Equals(ZoneLookup.NormalizeHost(best.Name), address.Host, StringComparison.Ordinal);
        PastedMatch = plainLocal ? null : new PastedZoneMatch(address, best.Id, best.Name, best.Account);
    }

    /// <summary>Opens the matched zone, switching account first when it belongs to another one.</summary>
    public async Task<ZoneDisplayItem?> OpenPastedMatchAsync(bool select = true)
    {
        if (PastedMatch is not { } match) return null;
        if (match.OtherAccount is { } account) await SwitchAccountAsync(account).ConfigureAwait(true);
        var zone = _allZones.FirstOrDefault(z => string.Equals(z.Id, match.ZoneId, StringComparison.Ordinal));
        if (zone is not null && select) SelectZone(zone);
        return zone;
    }

    /// <summary>Opens the matched zone and asks for a selective purge of the pasted URL.</summary>
    public async Task PurgePastedUrlAsync()
    {
        if (PastedMatch?.Address.Url is not { } url) return;
        var zone = await OpenPastedMatchAsync(select: false).ConfigureAwait(true);
        if (zone is not null) SelectivePurgeRequested?.Invoke(this, new SelectivePurgeRequest(zone, url));
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand]
    private void OpenAbout() => AboutRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void OpenSettings() => SettingsRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void ToggleFavorite(ZoneDisplayItem? zone)
    {
        if (zone is not null) SetFavorite(zone, !zone.IsFavorite);
    }

    /// <summary>
    /// Marks or unmarks one zone. Idempotent: the star's Checked/Unchecked also
    /// fire when a recycled list container is re-bound, and then the stored
    /// state already matches, so nothing is written. It deliberately does not
    /// re-sort or rebuild the list: doing that from inside the toggle event
    /// crashed the app (access violation in Microsoft.UI.Xaml.dll, reproduced
    /// in the VM by toggling through UI Automation) and moved the row away from
    /// under the pointer and the keyboard focus (U-14).
    /// </summary>
    public void SetFavorite(ZoneDisplayItem zone, bool favorite)
    {
        if (zone.IsFavorite != favorite) zone.IsFavorite = favorite;
        var ownerId = _store.GetActiveAccountId();
        _store.UpdateFavorites(f => FavoritesEditor.Set(f, zone.Id, zone.Name, favorite, ownerId, DateTimeOffset.UtcNow));
        OnPropertyChanged(nameof(HasFavorites));
        OnPropertyChanged(nameof(FavoriteCount));
    }

    // U-12: a ComboBox drops its selection when its ItemsSource is replaced, and
    // the TwoWay binding then writes null back (or leaves the box showing nothing
    // while the view-model still holds the old value). Either way the filter
    // rendered blank. Keep the previous choice if it still exists, else "All
    // accounts", and always re-announce it so the ComboBox selects it again.
    private void SetAccountFilters(IReadOnlyList<string> filters)
    {
        var previous = SelectedAccountFilter;
        AvailableAccountFilters = filters;
        var keep = previous is not null && filters.Contains(previous, StringComparer.Ordinal)
            ? previous
            : AllAccountsFilter;
        SelectedAccountFilter = keep;
        OnPropertyChanged(nameof(SelectedAccountFilter));
    }

    partial void OnSearchTextChanged(string value) => RefreshFilter();

    partial void OnSelectedAccountFilterChanged(string value)
    {
        RefreshFilter();
        OnPropertyChanged(nameof(HasAccountFilterActive));
        OnPropertyChanged(nameof(AccountFilterZoneCount));
    }

    private void RefreshFilter()
    {
        var query = SearchText?.Trim() ?? string.Empty;
        var accountFilter = SelectedAccountFilter ?? AllAccountsFilter;
        UpdatePastedMatch();

        IEnumerable<ZoneDisplayItem> filtered = _allZones;
        if (PastedMatch is { OtherAccount: null } local)
        {
            // R1: a pasted URL shows the zone it belongs to, whatever the account filter.
            filtered = filtered.Where(z => string.Equals(z.Id, local.ZoneId, StringComparison.Ordinal));
            query = string.Empty;
        }
        else if (PastedMatch is not null || HasPastedNoMatch)
        {
            filtered = Array.Empty<ZoneDisplayItem>();
            query = string.Empty;
        }
        else if (!string.Equals(accountFilter, AllAccountsFilter, StringComparison.Ordinal))
        {
            filtered = filtered.Where(z => string.Equals(z.AccountName, accountFilter, StringComparison.OrdinalIgnoreCase));
        }
        if (query.Length > 0)
        {
            filtered = filtered.Where(z => z.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        var sorted = filtered
            .OrderByDescending(z => z.IsFavorite)
            .ThenBy(z => z.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Zones.Clear();
        foreach (var z in sorted) Zones.Add(z);

        ZonesGrouped.Clear();
        foreach (var bucket in sorted
                     .GroupBy(z => z.AccountName ?? "Cloudflare", StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var group = new ZoneGroup(bucket.Key);
            foreach (var zone in bucket) group.Add(zone);
            ZonesGrouped.Add(group);
        }

        OnPropertyChanged(nameof(HasZones));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsSearchEmpty));
    }
}

public sealed class ZoneGroup : ObservableCollection<ZoneDisplayItem>
{
    public string Key { get; }

    public ZoneGroup(string key) => Key = key;

    public override string ToString() => Key;
}

public sealed partial class ZoneDisplayItem : ObservableObject
{
    public string Id { get; }
    public string Name { get; }
    public string Status { get; }
    public string? Plan { get; }
    public string? AccountName { get; }
    public IReadOnlyList<string>? NameServers { get; }
    public DateTimeOffset? CreatedOn { get; }

    /// <summary>Cloudflare's account id (for the dashboard link), when known.</summary>
    public string? CloudflareAccountId { get; init; }

    [ObservableProperty]
    private bool _isFavorite;

    /// <summary>When Development Mode ends, if it was on when the zone was fetched.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDevModeOn))]
    [NotifyPropertyChangedFor(nameof(DevModeA11yText))]
    private DateTimeOffset? _devModeEndsAt;

    public ZoneDisplayItem(
        string id,
        string name,
        string status,
        string? plan,
        string? accountName,
        IReadOnlyList<string>? nameServers = null,
        DateTimeOffset? createdOn = null,
        bool isFavorite = false,
        DateTimeOffset? devModeEndsAt = null)
    {
        Id = id;
        Name = name;
        Status = status;
        Plan = plan;
        AccountName = accountName;
        NameServers = nameServers;
        CreatedOn = createdOn;
        _isFavorite = isFavorite;
        _devModeEndsAt = devModeEndsAt;
    }

    /// <summary>Time left in Development Mode, or null when it is off (or has ended since).</summary>
    public TimeSpan? DevModeTimeLeft
        => DevModeEndsAt is { } end && end > DateTimeOffset.UtcNow ? end - DateTimeOffset.UtcNow : null;

    public bool IsDevModeOn => DevModeTimeLeft is not null;

    /// <summary>What a screen reader says for the badge (never colour alone).</summary>
    public string DevModeA11yText => DevModeTimeLeft is { } left
        ? L.Format("devMode_a11yFmt", PurgeText.Duration(left))
        : string.Empty;

    public bool IsActive => string.Equals(Status, "active", StringComparison.OrdinalIgnoreCase);

    public string StatusDisplay => Status.Length == 0
        ? Status
        : char.ToUpper(Status[0], CultureInfo.InvariantCulture) + Status[1..];

    public string Meta => string.Join(" · ", new[] { Plan, AccountName }
        .Where(s => !string.IsNullOrEmpty(s))!);

    public string AccountDisplay => string.IsNullOrEmpty(AccountName) ? "—" : AccountName;
    public string PlanDisplay => string.IsNullOrEmpty(Plan) ? "—" : Plan;

    public string NameServersDisplay => NameServers is { Count: > 0 } ns
        ? string.Join(Environment.NewLine, ns)
        : "—";

    public string CreatedOnDisplay => CreatedOn is { } date
        ? date.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.CurrentCulture)
        : "—";

    // A-6: ListView items without an explicit name are read by Narrator as
    // ToString(), which was the type name.
    // Development Mode is part of the name so Narrator reads it with the zone.
    public override string ToString() => IsDevModeOn ? $"{Name}, {DevModeA11yText}" : Name;

    public static ZoneDisplayItem FromZone(Zone zone, bool isFavorite = false)
        => new(
            zone.Id,
            zone.Name,
            zone.Status,
            zone.PlanName,
            zone.AccountName,
            zone.NameServers,
            zone.CreatedOn,
            isFavorite,
            DevModeEnd(zone, DateTimeOffset.UtcNow))
        {
            CloudflareAccountId = zone.AccountId,
        };

    public static DateTimeOffset? DevModeEnd(Zone zone, DateTimeOffset now)
        => zone.IsDevelopmentModeOn ? now.AddSeconds(zone.DevelopmentModeSeconds) : null;
}

/// <summary>
/// R1: a pasted URL or host and the zone it belongs to. <c>OtherAccount</c> is
/// set when the zone belongs to a signed-in account other than the active one.
/// </summary>
public sealed record PastedZoneMatch(PastedAddress Address, string ZoneId, string ZoneName, StoredAccount? OtherAccount);

public sealed record SelectivePurgeRequest(ZoneDisplayItem Zone, string Url);

public sealed record PurgeOutcome(bool Success, string Message, bool Cancelled = false)
{
    public static PurgeOutcome Ok(string purgeId) => new(true, L.Format("purge_queuedIdFmt", purgeId));
    public static PurgeOutcome Failure(string message, bool cancelled = false) => new(false, message, cancelled);
}

