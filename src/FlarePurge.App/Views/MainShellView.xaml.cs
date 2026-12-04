using System;
using System.Linq;
using System.Threading.Tasks;
using FlarePurge.App.Localization;
using FlarePurge.App.ViewModels;
using FlarePurge.Core.Auth;
using FlarePurge.Core.Edition;
using FlarePurge.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

using FlarePurge.App.Theming;

namespace FlarePurge.App.Views;

public sealed partial class MainShellView : UserControl
{
    private readonly ZoneListViewModel _zoneListVm;
    private readonly IAccountStore _store;
    private readonly IKeychainProvider _keychain;

    private ZoneListView? _zoneListView;
    private ZoneDisplayItem? _selectedZone;
    private string? _pendingSelectiveUrl;

    public event EventHandler? AddAccountRequested;
    public event EventHandler? SignedOutOfAll;

    private readonly DispatcherTimer _lastUpdatedTimer = new() { Interval = TimeSpan.FromSeconds(30) };

    public MainShellView(ZoneListViewModel zoneListVm, IAccountStore store, IKeychainProvider keychain)
    {
        _zoneListVm = zoneListVm;
        _store = store;
        _keychain = keychain;

        InitializeComponent();

        _zoneListVm.ZoneSelected += OnZoneSelected;
        _zoneListVm.ZoneSelected += (_, _) => DispatcherQueue.TryEnqueue(HideEditionPage);
        // R1: a pasted URL opens its zone with a selective purge of that URL.
        _zoneListVm.SelectivePurgeRequested += (_, request) => DispatcherQueue.TryEnqueue(() =>
        {
            _selectedZone = request.Zone;
            _pendingSelectiveUrl = request.Url;
            UpdateRightPane();
        });
        _zoneListVm.AccountDetailsChanged += (_, _) => DispatcherQueue.TryEnqueue(RefreshAccounts);
        _zoneListVm.SettingsRequested += (_, _) => DispatcherQueue.TryEnqueue(() => Safe.Fire(XamlRoot, OpenSettingsModalAsync));
        _zoneListVm.AboutRequested += (_, _) => DispatcherQueue.TryEnqueue(() => Safe.Fire(XamlRoot, OpenAboutModalAsync));
        _zoneListVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ZoneListViewModel.LastUpdatedLabel)
                || e.PropertyName == nameof(ZoneListViewModel.LastUpdatedAt)
                || e.PropertyName == nameof(ZoneListViewModel.IsLoading))
            {
                DispatcherQueue.TryEnqueue(UpdateStatusBar);
            }
        };

        // The status bar shows what Windows says about the network, live.
        _network = App.Services.GetRequiredService<FlarePurge.Core.Net.INetworkStatus>();
        void OnNetworkChanged(object? s, EventArgs e) => DispatcherQueue.TryEnqueue(UpdateNetworkStatus);
        Loaded += (_, _) => { _network.Changed += OnNetworkChanged; UpdateNetworkStatus(); };
        Unloaded += (_, _) => _network.Changed -= OnNetworkChanged;

        _lastUpdatedTimer.Tick += (_, _) => UpdateStatusBar();
        Loaded += (_, _) => { _lastUpdatedTimer.Start(); UpdateStatusBar(); };
        Unloaded += (_, _) => _lastUpdatedTimer.Stop();

        _zoneListView = new ZoneListView(_zoneListVm);
        _zoneListView.ReauthRequested += (_, _) => AddAccountRequested?.Invoke(this, EventArgs.Empty);
        ListHost.Content = _zoneListView;

        Loaded += (_, _) => RefreshAccounts();
        // The edition module starts after the window is created, so its
        // sidebar pages are asked for once the shell is on screen.
        Loaded += (_, _) => BuildEditionNav();
        UpdateRightPane();
    }

    // ── Edition pages (Slot.SidebarItems) ─────────────────────────────

    private readonly System.Collections.Generic.Dictionary<string, (SidebarPage Page, Border Indicator)> _editionPages = new();
    private string? _shownPage;

    private bool _editionNavBuilt;

    private void BuildEditionNav()
    {
        if (_editionNavBuilt) return;
        _editionNavBuilt = true;
        try
        {
            foreach (var c in App.Services.GetRequiredService<IEdition>().Contributions(Slot.SidebarItems))
            {
                if (c.Create(SlotContext.None) is not SidebarPage page) continue;
                var indicator = new Border
                {
                    Width = 3, Height = 16,
                    Background = ThemeBrush("FPAccentBrush"),
                    CornerRadius = new CornerRadius(2),
                    VerticalAlignment = VerticalAlignment.Center,
                    Visibility = Visibility.Collapsed,
                };
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                row.Children.Add(indicator);
                row.Children.Add(new FontIcon { Glyph = page.Glyph, FontSize = 14, Foreground = ThemeBrush("FPTextSecondaryBrush") });
                row.Children.Add(new TextBlock
                {
                    Text = page.Title,
                    Style = TryStyle("FPBodyStyle"),
                    Foreground = ThemeBrush("FPTextSecondaryBrush"),
                });
                var button = new Button
                {
                    Content = row,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(8),
                    Margin = new Thickness(0, 1, 0, 1),
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, page.Title);
                var id = c.Id;
                button.Click += (_, _) => ShowEditionPage(id);
                EditionNavHost.Children.Add(button);
                _editionPages[id] = (page, indicator);
            }
        }
        catch (Exception ex)
        {
            // An edition must never break the main screen.
            App.LogHandledException(ex, "Edition.SidebarItems");
        }
    }

    /// <summary>Shows an edition page in place of the zone list and detail.</summary>
    public void ShowEditionPage(string contributionId)
    {
        if (!_editionPages.TryGetValue(contributionId, out var entry)) return;
        try
        {
            if (_shownPage != contributionId || PageHost.Content is null)
                PageHost.Content = entry.Page.CreateContent();
        }
        catch (Exception ex)
        {
            App.LogHandledException(ex, "Edition.Page");
            return;
        }
        _shownPage = contributionId;
        PageHost.Visibility = Visibility.Visible;
        ListHost.Visibility = Visibility.Collapsed;
        DetailHost.Visibility = Visibility.Collapsed;
        EmptySelectionPanel.Visibility = Visibility.Collapsed;
        NavZonesIndicator.Visibility = Visibility.Collapsed;
        foreach (var (id, (_, indicator)) in _editionPages)
            indicator.Visibility = id == contributionId ? Visibility.Visible : Visibility.Collapsed;
    }

    private void HideEditionPage()
    {
        if (_shownPage is null) return;
        _shownPage = null;
        PageHost.Visibility = Visibility.Collapsed;
        PageHost.Content = null;
        ListHost.Visibility = Visibility.Visible;
        DetailHost.Visibility = Visibility.Visible;
        NavZonesIndicator.Visibility = Visibility.Visible;
        foreach (var (_, (_, indicator)) in _editionPages) indicator.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// Opens a zone (switching to its account first) and, with
    /// <paramref name="selectiveUrl"/>, the selective purge filled in with it,
    /// so the user confirms the purge there. False when the zone is not found.
    /// </summary>
    public async Task<bool> OpenZoneAsync(string accountId, string zoneId, string? selectiveUrl = null,
        FlarePurge.Core.Purge.PurgeSource source = FlarePurge.Core.Purge.PurgeSource.App)
    {
        var account = _store.LoadAccounts().FirstOrDefault(a => a.Id == accountId);
        if (account is null) return false;
        HideEditionPage();
        if (!string.Equals(account.Id, _store.GetActiveAccountId(), StringComparison.Ordinal))
        {
            await _zoneListVm.SwitchAccountAsync(account).ConfigureAwait(true);
            RefreshAccounts();
        }
        // The first load may still be running (an app just opened by a link).
        for (var i = 0; i < 100 && _zoneListVm.FindZone(zoneId) is null && _zoneListVm.IsLoading; i++)
            await Task.Delay(100).ConfigureAwait(true);
        if (_zoneListVm.FindZone(zoneId) is not { } zone) return false;
        _selectedZone = zone;
        _pendingSelectiveUrl = selectiveUrl;
        _pendingSource = source;
        UpdateRightPane();
        return true;
    }

    private FlarePurge.Core.Purge.PurgeSource _pendingSource;

    private void UpdateStatusBar()
    {
        if (_zoneListVm.HasLastUpdated)
        {
            LastUpdatedText.Text = _zoneListVm.LastUpdatedLabel;
            LastUpdatedText.Visibility = Visibility.Visible;
        }
        else
        {
            LastUpdatedText.Visibility = Visibility.Collapsed;
        }
        RefreshZonesButton.IsEnabled = !_zoneListVm.IsLoading;
    }

    private readonly FlarePurge.Core.Net.INetworkStatus _network;
    private FlarePurge.Core.Net.Connectivity? _shownConnectivity;

    private void UpdateNetworkStatus()
    {
        var now = _network.Current;
        if (now == _shownConnectivity) return;
        var wasShown = _shownConnectivity is not null;
        var cameBack = wasShown && now == FlarePurge.Core.Net.Connectivity.Online;
        _shownConnectivity = now;
        // Back online after a load failed: try again without waiting for a click.
        if (cameBack && _zoneListVm.ShowRetry && !_zoneListVm.IsLoading)
            _ = _zoneListVm.LoadCommand.ExecuteAsync(null);
        OnlineDot.Visibility = now == FlarePurge.Core.Net.Connectivity.Online ? Visibility.Visible : Visibility.Collapsed;
        NoInternetDot.Visibility = now == FlarePurge.Core.Net.Connectivity.NoInternet ? Visibility.Visible : Visibility.Collapsed;
        OfflineDot.Visibility = now == FlarePurge.Core.Net.Connectivity.Offline ? Visibility.Visible : Visibility.Collapsed;
        NetworkText.Text = L.S(now switch
        {
            FlarePurge.Core.Net.Connectivity.Offline => "status_offline",
            FlarePurge.Core.Net.Connectivity.NoInternet => "status_noInternet",
            _ => "mac_status_connected",
        });
        // Narrator hears a change (not the first reading at launch).
        if (wasShown
            && Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(NetworkText) is { } peer)
            peer.RaiseAutomationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    private void OnRefreshZonesClick(object sender, RoutedEventArgs e)
        => Safe.Fire(XamlRoot, () => _zoneListVm.RefreshCommand.ExecuteAsync(null));

    public void RefreshAfterStoreChange()
    {
        RefreshAccounts();
        _ = _zoneListVm.LoadCommand.ExecuteAsync(null);
        _selectedZone = null;
        UpdateRightPane();
    }

    private void RefreshAccounts()
    {
        AccountsList.Children.Clear();
        var activeId = _store.GetActiveAccountId();
        foreach (var account in _store.LoadAccounts().OrderBy(a => a.Label, StringComparer.OrdinalIgnoreCase))
        {
            AccountsList.Children.Add(BuildAccountItem(account, isActive: account.Id == activeId));
        }
    }

    private Button BuildAccountItem(StoredAccount account, bool isActive)
    {
        var indicator = new Border
        {
            Width = 3,
            Height = 28,
            Background = ThemeBrush("FPAccentBrush"),
            CornerRadius = new CornerRadius(2),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = isActive ? Visibility.Visible : Visibility.Collapsed,
        };

        var label = new TextBlock
        {
            Text = account.Label,
            Style = TryStyle("FPBodyLargeStyle"),
        };
        var textStack = new StackPanel { Spacing = 2 };
        textStack.Children.Add(label);

        // U-9: under the label, the Cloudflare account name(s) the token reaches
        // (not the internal keychain slot it used to show), or nothing.
        var details = AccountDetails.Subtitle(account);
        if (details is not null)
        {
            var detailsText = new TextBlock
            {
                Text = details,
                Style = TryStyle("FPCaptionStyle"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            };
            ToolTipService.SetToolTip(detailsText, details);
            textStack.Children.Add(detailsText);
        }

        // A Grid, not a horizontal StackPanel: a StackPanel gives the text unlimited width,
        // so the ellipsis never appeared and the button clipped the subtitle (on its
        // left edge in right-to-left languages).
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(textStack, 1);
        row.Children.Add(indicator);
        row.Children.Add(textStack);

        var btn = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 8, 8, 8),
            Margin = new Thickness(0, 1, 0, 1),
            Tag = account.Id,
            Background = isActive
                ? (Brush?)ThemeBrush("FPAccentSubtleBrush") ?? new SolidColorBrush(Microsoft.UI.Colors.Transparent)
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        // A-2: a Button whose content is a panel has no automatic name.
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, account.Label);
        if (details is not null)
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(btn, details);

        btn.Click += OnAccountItemClick;

        var flyout = new MenuFlyout();
        var signOut = new MenuFlyoutItem
        {
            Text = L.S("accounts_signOut"),
            Tag = account.Id,
            Icon = new SymbolIcon(Symbol.LeaveChat),
        };
        signOut.Click += OnSignOutAccountClick;
        flyout.Items.Add(signOut);
        btn.ContextFlyout = flyout;

        return btn;
    }

    private Brush? ThemeBrush(string key) => ThemeBrushes.Get(this, key);

    private static Style? TryStyle(string key)
    {
        if (Application.Current.Resources.TryGetValue(key, out var value))
            return value as Style;
        return null;
    }

    private void OnAccountItemClick(object sender, RoutedEventArgs e)
        => Safe.Fire(XamlRoot, async () =>
        {
            if (sender is not Button btn || btn.Tag is not string id) return;
            if (string.Equals(id, _store.GetActiveAccountId(), StringComparison.Ordinal)) return;
            var account = _store.LoadAccounts().FirstOrDefault(a => a.Id == id);
            if (account is null) return;

            await _zoneListVm.SwitchAccountAsync(account).ConfigureAwait(true);
            _selectedZone = null;
            RefreshAccounts();
            UpdateRightPane();
        });

    private void OnSignOutAccountClick(object sender, RoutedEventArgs e)
        => Safe.Fire(XamlRoot, async () =>
        {
            if (sender is not FrameworkElement fe || fe.Tag is not string id) return;
            var account = _store.LoadAccounts().FirstOrDefault(a => a.Id == id);
            if (account is null) return;

            // The menu item is gone once its flyout closes, so anchor the
            // confirmation on the account's row in the sidebar.
            var anchor = AccountsList.Children.OfType<FrameworkElement>()
                .FirstOrDefault(c => c.Tag as string == id) ?? (FrameworkElement)AccountsList;
            if (!await ConfirmFlyout.ShowAsync(
                    anchor,
                    L.Format("accounts_signOutConfirmTitleFmt", account.Label),
                    L.S("accounts_signOutConfirmBody"),
                    L.S("accounts_signOut")).ConfigureAwait(true))
            {
                return;
            }

            // W-06: one Core sign-out for every path — token, cached zones and the
            // account's favourites go together (this path used to leave the zone cache).
            var result = AccountSignOut.SignOut(
                _store, _keychain, App.Services.GetRequiredService<IZoneCacheStore>(), id);
            if (!result.AccountRemoved) return;

            if (result.RemainingAccounts == 0)
            {
                SignedOutOfAll?.Invoke(this, EventArgs.Empty);
                return;
            }

            RefreshAfterStoreChange();
        });

    private void OnAddAccountClick(object sender, RoutedEventArgs e)
        => AddAccountRequested?.Invoke(this, EventArgs.Empty);

    private void OnNavZonesClick(object sender, RoutedEventArgs e)
    {
        HideEditionPage();
        _selectedZone = null;
        UpdateRightPane();
    }

    private void OnNavSettingsClick(object sender, RoutedEventArgs e) => Safe.Fire(XamlRoot, OpenSettingsModalAsync);
    private void OnNavAboutClick(object sender, RoutedEventArgs e) => Safe.Fire(XamlRoot, OpenAboutModalAsync);
    private void OnHistoryClick(object sender, RoutedEventArgs e)
        => Safe.Fire(XamlRoot, async () =>
        {
            if (XamlRoot is null) return;
            await AppDialogs.ShowHistoryAsync(XamlRoot).ConfigureAwait(true);
        });

    private async Task OpenSettingsModalAsync()
    {
        if (XamlRoot is null) return;
        var result = await AppDialogs.ShowSettingsAsync(XamlRoot).ConfigureAwait(true);

        if (result.AccountsChanged)
        {
            if (_store.GetActiveAccountId() is null)
            {
                SignedOutOfAll?.Invoke(this, EventArgs.Empty);
                return;
            }
            RefreshAfterStoreChange();
        }

        if (result.AddAccount)
            AddAccountRequested?.Invoke(this, EventArgs.Empty);
    }

    private async Task OpenAboutModalAsync()
    {
        if (XamlRoot is null) return;
        await AppDialogs.ShowAboutAsync(XamlRoot).ConfigureAwait(true);
    }

    private void OnZoneSelected(object? sender, ZoneDisplayItem zone)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _selectedZone = zone;
            UpdateRightPane();
        });
    }

    private void UpdateRightPane()
    {
        if (_selectedZone is null)
        {
            DetailHost.Content = null;
            EmptySelectionPanel.Visibility = Visibility.Visible;
            return;
        }

        var cache = App.Services.GetRequiredService<ICacheService>();
        var history = App.Services.GetRequiredService<FlarePurge.Core.Purge.IPurgeHistoryStore>();
        var detailVm = new ZoneDetailViewModel(_selectedZone, cache, history);
        var detailView = new ZoneDetailView(detailVm);
        detailView.BackRequested += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            _selectedZone = null;
            UpdateRightPane();
        });
        DetailHost.Content = detailView;
        EmptySelectionPanel.Visibility = Visibility.Collapsed;
        if (_pendingSelectiveUrl is { } url)
        {
            _pendingSelectiveUrl = null;
            var source = _pendingSource;
            _pendingSource = FlarePurge.Core.Purge.PurgeSource.App;
            detailView.StartSelectivePurge(url, source);
        }
    }
}
