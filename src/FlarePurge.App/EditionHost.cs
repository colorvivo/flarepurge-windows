using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FlarePurge.Core.Api;
using FlarePurge.Core.Auth;
using FlarePurge.Core.Edition;
using FlarePurge.Core.Models;
using FlarePurge.Core.Purge;
using FlarePurge.Core.Services;
using FlarePurge.Core.Status;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;

namespace FlarePurge.App;

/// <summary>What the app shares with the edition module at start-up.</summary>
internal sealed class EditionHost(
    IAccountStore store,
    IKillSwitch killSwitch,
    IZoneRequestSender zoneRequests,
    IPurgeHistoryStore history,
    IZoneCacheStore zoneCache,
    bool isDemoMode,
    Func<MainWindow?> window) : IHostContext
{
    private readonly ConcurrentDictionary<string, IZoneRequestSender> _senders = new(StringComparer.Ordinal);

    public string? ActiveAccountId => store.GetActiveAccountId();

    public IReadOnlyList<string> FavoriteZoneIds
        => FavoritesEditor.OrderedIds(store.GetFavorites());

    public bool IsServiceDisabled => killSwitch.IsDisabled;

    public string UiLanguage => store.GetPreferences().LanguageOverride;

    public IZoneRequestSender ZoneRequests => zoneRequests;

    public void RecordHistory(PurgeHistoryEntry entry) => history.Record(entry);

    public IReadOnlyList<PurgeHistoryEntry> GetHistory() => history.GetAll();

    public bool IsDemoMode => isDemoMode;

    public IReadOnlyList<HostAccount> Accounts
        => store.LoadAccounts()
            .OrderBy(a => a.Label, StringComparer.CurrentCultureIgnoreCase)
            .Select(a => new HostAccount(a.Id, a.Label, a.CloudflareAccountId))
            .ToList();

    public IReadOnlyList<HostFavorite> Favorites
    {
        get
        {
            var favorites = store.GetFavorites();
            var byId = favorites.GroupBy(f => f.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            return FavoritesEditor.OrderedIds(favorites)
                .Where(byId.ContainsKey)
                .Select(id => byId[id])
                .Select(f => new HostFavorite(f.Id, f.Name, f.AccountId))
                .ToList();
        }
    }

    public IReadOnlyList<Zone> CachedZones(string accountId)
    {
        if (isDemoMode) return DemoZones(accountId);
        try
        {
            return zoneCache.Get(accountId)?.Zones.Select(z => z.ToZone()).ToList() ?? [];
        }
        catch
        {
            return []; // the zone cache is best-effort
        }
    }

    public DateTimeOffset? CachedZonesFetchedAt(string accountId)
    {
        if (isDemoMode) return DateTimeOffset.UtcNow.AddMinutes(-3);
        try { return zoneCache.Get(accountId)?.FetchedAt; }
        catch { return null; }
    }

    public async Task<IReadOnlyList<Zone>> LoadZonesAsync(string accountId, CancellationToken ct = default)
    {
        if (isDemoMode)
        {
            await Task.Delay(300, ct).ConfigureAwait(false);
            return DemoZones(accountId);
        }
        killSwitch.ThrowIfDisabled();
        var zones = await new ZoneService(ClientFor(accountId)).FetchAllZonesAsync(null, ct).ConfigureAwait(false);
        try { zoneCache.Save(accountId, zones); } catch { /* best-effort */ }
        return zones;
    }

    public IZoneRequestSender ZoneRequestsFor(string accountId)
    {
        // Demo: the same stand-in for every account. Otherwise a sender bound
        // to that account's own token (the shared one uses the active account).
        if (isDemoMode || string.Equals(accountId, store.GetActiveAccountId(), StringComparison.Ordinal))
            return zoneRequests;
        return _senders.GetOrAdd(accountId, id => new ZoneRequestSender(ClientFor(id), killSwitch));
    }

    public object? DialogRoot => (window()?.Content as FrameworkElement)?.XamlRoot;

    public void BringToFront() => window()?.BringToFront();

    public Task<bool> OpenZoneAsync(string accountId, string zoneId)
        => window()?.Shell is { } shell ? shell.OpenZoneAsync(accountId, zoneId) : Task.FromResult(false);

    public void ShowPage(string contributionId) => window()?.Shell?.ShowEditionPage(contributionId);

    private static IApiClient ClientFor(string accountId)
    {
        var services = App.Services;
        return new ApiClient(
            services.GetRequiredService<HttpClient>(),
            services.GetRequiredService<RateLimiter>(),
            TokenProviderFactory.FromAccountId(
                services.GetRequiredService<IAccountStore>(),
                services.GetRequiredService<IKeychainProvider>(),
                accountId),
            services.GetRequiredService<FlarePurge.Core.Net.INetworkStatus>());
    }

    // The demo's two accounts each own the zones of their Cloudflare account.
    private IReadOnlyList<Zone> DemoZones(string accountId)
    {
        var cfAccount = store.LoadAccounts().FirstOrDefault(a => a.Id == accountId)?.CloudflareAccountId;
        return Demo.DemoData.Zones.Where(z => z.AccountId == cfAccount).ToList();
    }
}
