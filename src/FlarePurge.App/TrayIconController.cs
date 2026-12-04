using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using FlarePurge.App.Localization;
using FlarePurge.App.Views;
using FlarePurge.Core.Api;
using FlarePurge.Core.Purge;
using FlarePurge.Core.Auth;
using FlarePurge.Core.Services;
using FlarePurge.Core.Status;
using H.NotifyIcon;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace FlarePurge.App;

internal sealed class TrayIconController : IDisposable
{
    private readonly Window _window;
    private readonly IAccountStore _store;
    private readonly ICacheService _cache;
    private readonly IKillSwitch _killSwitch;
    private TaskbarIcon? _icon;
    private MenuFlyout? _menu;

    // F6: tray purges that are waiting on Cloudflare's rate limit (UI thread only).
    // The tooltip shows the countdown, a notification says so once per purge,
    // and the menu offers to cancel; cancelling stops every waiting tray purge.
    private readonly HashSet<TrayRun> _waiting = new();
    private CancellationTokenSource _trayCancel = new();

    private sealed class TrayRun
    {
        public bool Announced;
    }

    public TrayIconController(Window window, IAccountStore store, ICacheService cache, IKillSwitch killSwitch)
    {
        _window = window;
        _store = store;
        _cache = cache;
        _killSwitch = killSwitch;
    }

    public bool Initialize()
    {
        try
        {
            _menu = new MenuFlyout();
            // H.NotifyIcon's default ContextMenuMode (PopupMenu) converts the
            // flyout's items into a native popup menu without ever showing the
            // flyout, so MenuFlyout.Opening never fires and a menu filled lazily
            // there comes up empty (nothing appears on right-click). Build the
            // items eagerly instead: now, every time the menu opens, and whenever the
            // account store or the kill switch change.
            _menu.Opening += (_, _) => RebuildMenu();

            _icon = new TaskbarIcon
            {
                ToolTipText = "FlarePurge",
                IconSource = new BitmapImage(new Uri("ms-appx:///Assets/AppIcon.ico")),
                LeftClickCommand = new RelayCommand(ShowWindow),
                NoLeftClickDelay = true,
                ContextFlyout = _menu,
                // The menu is opened by OnTrayKeyboardEvent below, not by the
                // library's right-button handler (see there).
                MenuActivation = H.NotifyIcon.Core.PopupActivationMode.None,
                // Arabic / Hebrew: the native menu opens right to left
                // (H.NotifyIcon passes TPM_LAYOUTRTL when the icon is RightToLeft).
                FlowDirection = Theming.Appearance.UiFlowDirection(),
            };
            RebuildMenu();
            _killSwitch.Changed += OnStateChanged;
            _icon.TrayIcon.MessageWindow.KeyboardEventReceived += OnTrayKeyboardEvent;
            _icon.TrayIcon.MessageWindow.MouseEventReceived += OnTrayMouseEvent;
            // false: the default also puts the whole process in Efficiency Mode
            // (EcoQoS), which is meant for apps that start hidden in the tray.
            _icon.ForceCreate(enablesEfficiencyMode: false);
            return true;
        }
        catch
        {
            _icon = null;
            return false;
        }
    }

    // A-7 / U-19: the tray menu must open from the keyboard too. H.NotifyIcon only
    // opens it from mouse events, and turns the shell's keyboard notifications
    // into routed events that do nothing. With NOTIFYICON_VERSION_4 the shell
    // sends WM_CONTEXTMENU both after a right-click and for Shift+F10 / the
    // Menu key on the focused icon, with the icon's anchor point, so opening the
    // menu here (and not on right-button-up) serves mouse and keyboard alike and
    // never opens it twice. Enter / Space on the focused icon (NIN_KEYSELECT) do
    // what a left click does: show the window.
    private bool _menuOpen;

    private void OnTrayKeyboardEvent(object? sender, H.NotifyIcon.Core.MessageWindow.KeyboardEventReceivedEventArgs e)
    {
        switch (e.KeyboardEvent)
        {
            case H.NotifyIcon.Core.KeyboardEvent.ContextMenu:
                RunOnUi(() =>
                {
                    _rightClickPending = false;
                    _rightClickFallback?.Stop();
                    ShowMenu(e.Point);
                });
                break;
            case H.NotifyIcon.Core.KeyboardEvent.KeySelect:
                RunOnUi(ShowWindow);
                break;
        }
    }

    // Safety net: should a shell ever send the right-button-up without the
    // WM_CONTEXTMENU that follows it, open the menu anyway after a short wait.
    private bool _rightClickPending;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _rightClickFallback;

    private System.Drawing.Point _rightClickPoint;

    private void OnTrayMouseEvent(object? sender, H.NotifyIcon.Core.MessageWindow.MouseEventReceivedEventArgs e)
    {
        if (e.MouseEvent != H.NotifyIcon.Core.MouseEvent.IconRightMouseUp) return;
        var point = e.Point;
        RunOnUi(() =>
        {
            if (_rightClickFallback is null)
            {
                _rightClickFallback = _window.DispatcherQueue.CreateTimer();
                _rightClickFallback.Interval = TimeSpan.FromMilliseconds(400);
                _rightClickFallback.IsRepeating = false;
                _rightClickFallback.Tick += (_, _) =>
                {
                    if (!_rightClickPending) return;
                    _rightClickPending = false;
                    ShowMenu(_rightClickPoint);
                };
            }
            _rightClickPoint = point;
            _rightClickPending = true;
            _rightClickFallback.Stop();
            _rightClickFallback.Start();
        });
    }

    private void ShowMenu(System.Drawing.Point anchor)
    {
        if (_icon is null || _menuOpen) return;
        _menuOpen = true;
        try
        {
            RebuildMenu();
            // Blocks in the native menu loop until the menu closes.
            _icon.ShowContextMenu(MenuAnchor(anchor));
        }
        catch
        {
            // A menu that can't be shown must not take the app down.
        }
        finally
        {
            _menuOpen = false;
        }
    }

    // The library bottom-aligns the menu on the point it is given. For a
    // keyboard request the shell's anchor sits inside the taskbar, so the
    // bottom of the menu (Quit) ended up hidden behind it. Lift the bottom edge
    // to the top of the icon (for a right-click too: the menu opens just above).
    private System.Drawing.Point MenuAnchor(System.Drawing.Point anchor)
    {
        if (_icon is null) return anchor;
        var id = new NotifyIconIdentifier
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NotifyIconIdentifier>(),
            guidItem = _icon.TrayIcon.Id,
        };
        if (Shell_NotifyIconGetRect(ref id, out var rect) != 0) return anchor;
        return new System.Drawing.Point(anchor.X, Math.Min(anchor.Y, rect.Top));
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NotifyIconIdentifier
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public Guid guidItem;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern int Shell_NotifyIconGetRect(ref NotifyIconIdentifier identifier, out NativeRect iconLocation);

    private void RunOnUi(Action action)
    {
        if (_window.DispatcherQueue.HasThreadAccess) action();
        else _window.DispatcherQueue.TryEnqueue(() => action());
    }

    private void OnStateChanged(object? sender, EventArgs e)
        => _window.DispatcherQueue.TryEnqueue(RebuildMenu);

    public void RebuildMenu()
    {
        if (_menu is null) return;
        _menu.Items.Clear();

        // W-05: while the remote kill switch is on, the tray offers no purge or
        // account actions at all — only the status line, Open and Quit.
        if (_killSwitch.IsDisabled)
        {
            AppendHeader(L.S("killSwitch_title"));
            _menu.Items.Add(new MenuFlyoutSeparator());
            _menu.Items.Add(new MenuFlyoutItem { Text = L.S("tray_openApp"), Command = new RelayCommand(ShowWindow) });
            _menu.Items.Add(new MenuFlyoutSeparator());
            _menu.Items.Add(new MenuFlyoutItem { Text = L.S("tray_quit"), Command = new RelayCommand(Quit) });
            return;
        }

        if (_waiting.Count > 0)
        {
            _menu.Items.Add(new MenuFlyoutItem
            {
                Text = L.S("tray_cancelWaiting"),
                Command = new RelayCommand(CancelWaitingPurges),
            });
            _menu.Items.Add(new MenuFlyoutSeparator());
        }

        var accounts = _store.LoadAccounts();
        var activeId = _store.GetActiveAccountId();
        if (accounts.Count >= 2)
        {
            AppendHeader(L.S("tray_accountsHeader"));
            foreach (var account in accounts.OrderBy(a => a.Label, StringComparer.OrdinalIgnoreCase))
            {
                var captured = account;
                var item = new ToggleMenuFlyoutItem
                {
                    Text = account.Label,
                    IsChecked = account.Id == activeId,
                    Command = new RelayCommand(() => SwitchAccount(captured)),
                };
                _menu.Items.Add(item);
            }
            _menu.Items.Add(new MenuFlyoutSeparator());
        }

        var favorites = _store.GetFavorites();
        if (favorites.Count > 0)
        {
            AppendHeader(L.S("tray_favouritesHeader"));
            foreach (var fav in favorites.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            {
                var captured = fav;
                var item = new MenuFlyoutItem
                {
                    Text = L.Format("tray_purgeFmt", fav.Name),
                    Command = new AsyncRelayCommand(() => PurgeFavoriteAsync(captured)),
                };
                _menu.Items.Add(item);
            }
            if (favorites.Count > 1)
            {
                // The list purges the ACTIVE account's favourites; the tray purges
                // every account's (David, 2 Dec 2026). With two or more accounts the
                // text says so, so the two counts don't look contradictory.
                var allItem = new MenuFlyoutItem
                {
                    Text = accounts.Count >= 2
                        ? L.Format("tray_purgeFavsAllAccountsFmt", favorites.Count)
                        : L.Format("tray_purgeAllFmt", favorites.Count),
                    Command = new AsyncRelayCommand(PurgeAllFavoritesFromMenuAsync),
                };
                _menu.Items.Add(allItem);
            }
            _menu.Items.Add(new MenuFlyoutSeparator());
        }

        // Items added by the edition module (none in the free edition).
        MenuFlyoutItemBase[] extra;
        try
        {
            extra = App.Services.GetRequiredService<FlarePurge.Core.Edition.IEdition>()
            .Contributions(FlarePurge.Core.Edition.Slot.TrayMenu)
            .SelectMany(c => c.Create(FlarePurge.Core.Edition.SlotContext.None) switch
            {
                MenuFlyoutItemBase single => new[] { single },
                System.Collections.IEnumerable many => many.OfType<MenuFlyoutItemBase>().ToArray(),
                _ => Array.Empty<MenuFlyoutItemBase>(),
            }).ToArray();
        }
        catch (Exception ex)
        {
            // An edition must never break the tray menu.
            App.LogHandledException(ex, "Edition.TrayMenu");
            extra = [];
        }
        if (extra.Length > 0)
        {
            foreach (var item in extra) _menu.Items.Add(item);
            _menu.Items.Add(new MenuFlyoutSeparator());
        }

        var openItem = new MenuFlyoutItem { Text = L.S("tray_openApp"), Command = new RelayCommand(ShowWindow) };
        _menu.Items.Add(openItem);
        _menu.Items.Add(new MenuFlyoutSeparator());
        _menu.Items.Add(new MenuFlyoutItem { Text = L.S("tray_quit"), Command = new RelayCommand(Quit) });
    }

    private void AppendHeader(string label)
    {
        var header = new MenuFlyoutItem
        {
            Text = label,
            IsEnabled = false,
            FontSize = 10,
        };
        _menu?.Items.Add(header);
    }

    private void SwitchAccount(StoredAccount account)
    {
        if (string.Equals(account.Id, _store.GetActiveAccountId(), StringComparison.Ordinal)) return;
        _store.SetActiveAccountId(account.Id);

        _window.DispatcherQueue.TryEnqueue(() =>
        {
            if (_window is MainWindow main)
                main.RefreshAfterStoreChange();
        });
    }

    // C4: a favourite is purgeable only with the token of the account that owns it,
    // but _cache uses whichever account is ACTIVE — so purging a favourite from
    // another account 403/404s. Build a client bound to the favourite's own account.
    // Legacy favourites (no recorded owner) and demo mode fall back to _cache.
    private ICacheService CacheFor(FavoriteZone fav)
    {
        if (App.IsDemoMode || string.IsNullOrEmpty(fav.AccountId)) return _cache;

        var keychain = App.Services.GetRequiredService<IKeychainProvider>();
        var http = App.Services.GetRequiredService<HttpClient>();
        var rateLimiter = App.Services.GetRequiredService<RateLimiter>();
        var api = new ApiClient(http, rateLimiter, TokenProviderFactory.FromAccountId(_store, keychain, fav.AccountId),
            App.Services.GetRequiredService<FlarePurge.Core.Net.INetworkStatus>());
        return new CacheService(api, _killSwitch);
    }

    // The tray purges the whole zone, so it honours the same "confirm purge
    // everything" preference as the detail pane (it used to purge on a single
    // click with no confirmation), and both tray purges are recorded in the
    // session history like any other purge (U-5).
    private async Task PurgeFavoriteAsync(FavoriteZone fav)
    {
        if (_store.GetPreferences().ConfirmPurgeEverything
            && !await ConfirmAsync(
                L.Format("purgeConfirm_titleFmt", fav.Name),
                L.S("purgeConfirm_bodyLong"),
                L.S("mac_purge_cta_all")))
        {
            return;
        }
        var run = new TrayRun();
        var waits = TrayProgress(run);
        try
        {
            var result = await CacheFor(fav).PurgeEverythingAsync(fav.Id, _trayCancel.Token, waits).ConfigureAwait(false);
            History.Record(new PurgeHistoryEntry(
                DateTimeOffset.Now, PurgeKind.Everything, fav.Name, 1, true, result.Id, null) { Source = PurgeSource.Tray });
            ShowBalloon(L.Format("tray_balloonPurgedTitleFmt", fav.Name), L.Format("tray_balloonPurgeIdFmt", result.Id));
        }
        catch (CloudflareApiException ex) when (ex.Error is CloudflareApiError.Cancelled)
        {
            ShowBalloon(L.Format("tray_balloonFailedTitleFmt", fav.Name), L.S("rateLimit_cancelled"));
        }
        catch (CloudflareApiException ex)
        {
            History.Record(new PurgeHistoryEntry(
                DateTimeOffset.Now, PurgeKind.Everything, fav.Name, 1, false, null, ex.Error.UserMessage) { Source = PurgeSource.Tray });
            ShowBalloon(L.Format("tray_balloonFailedTitleFmt", fav.Name), ex.Error.UserMessage);
        }
        finally
        {
            RunOnUi(() => EndWait(run));
        }
    }

    // Created on the UI thread, so reports land there.
    private Progress<PurgeProgress> TrayProgress(TrayRun run) => new(p =>
    {
        if (p is PurgeProgress.Waiting w)
        {
            var seconds = (int)Math.Ceiling(w.Remaining.TotalSeconds);
            if (_waiting.Add(run)) RebuildMenu();
            if (_icon is not null) _icon.ToolTipText = L.Format("tray_waitingTooltipFmt", seconds);
            if (!run.Announced)
            {
                run.Announced = true;
                ShowBalloon(L.S("tray_waitingBalloonTitle"), L.Format("tray_waitingBalloonBodyFmt", seconds));
            }
        }
        else
        {
            EndWait(run);
        }
    });

    private void EndWait(TrayRun run)
    {
        if (!_waiting.Remove(run)) return;
        if (_waiting.Count == 0 && _icon is not null) _icon.ToolTipText = "FlarePurge";
        RebuildMenu();
    }

    private void CancelWaitingPurges()
    {
        var old = _trayCancel;
        _trayCancel = new CancellationTokenSource();
        // Not disposed: purges still holding its token check it after the cancel.
        old.Cancel();
    }

    private static IPurgeHistoryStore History => App.Services.GetRequiredService<IPurgeHistoryStore>();

    // W-12: the tray's "purge all favourites" honours the same bulk-confirm
    // preference as the in-app bulk buttons. The window is brought forward to host
    // the dialog; if it can't be shown (another dialog open, no XamlRoot) nothing
    // is purged — an unconfirmable bulk purge must fail safe.
    private async Task PurgeAllFavoritesFromMenuAsync()
    {
        var count = _store.GetFavorites().Count;
        if (count == 0) return;
        var allAccounts = _store.LoadAccounts().Count >= 2;
        if (_store.GetPreferences().ConfirmBulkPurge
            && !await ConfirmAsync(
                count == 1 ? L.S("bulk_confirmFavOne")
                    : allAccounts ? L.Format("bulk_confirmFavsAllAccountsFmt", count)
                    : L.Format("bulk_confirmFavsFmt", count),
                allAccounts ? L.S("bulk_confirmFavsAllAccountsBody") : L.S("bulk_confirmFavsBody"),
                L.S("bulk_confirmFavsCta")))
        {
            return;
        }
        await PurgeAllFavoritesAsync().ConfigureAwait(false);
    }

    private async Task<bool> ConfirmAsync(string title, string body, string cta)
    {
        try
        {
            ShowWindow();
            var root = (_window.Content as FrameworkElement)?.XamlRoot;
            if (root is null) return false;
            return await AppDialogs.ShowPurgeConfirmAsync(root, title, body, cta);
        }
        catch
        {
            return false;
        }
    }

    private async Task PurgeAllFavoritesAsync()
    {
        var favorites = _store.GetFavorites();
        if (favorites.Count == 0) return;
        if (_killSwitch.IsDisabled)
        {
            ShowBalloon(L.S("killSwitch_title"), new CloudflareApiError.ServiceDisabled().UserMessage);
            return;
        }

        var run = new TrayRun();
        var waits = TrayProgress(run);
        var token = _trayCancel.Token;
        var outcomes = new ConcurrentBag<(string Name, bool Success)>();
        try
        {
            await Parallel.ForEachAsync(
                favorites,
                new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = token },
                async (fav, ct) =>
                {
                    try
                    {
                        await CacheFor(fav).PurgeEverythingAsync(fav.Id, ct, waits).ConfigureAwait(false);
                        outcomes.Add((fav.Name, true));
                    }
                    catch (CloudflareApiException ex) when (ex.Error is CloudflareApiError.Cancelled)
                    {
                        // Not sent: counted below as not purged.
                    }
                    catch (CloudflareApiException)
                    {
                        outcomes.Add((fav.Name, false));
                    }
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancelled from the tray menu while waiting on the rate limit.
        }
        finally
        {
            RunOnUi(() => EndWait(run));
        }

        var success = outcomes.Count(o => o.Success);
        // Every favourite counts: the ones a cancel left unsent are not purged.
        var total = favorites.Count;
        History.Record(new PurgeHistoryEntry(
            DateTimeOffset.Now, PurgeKind.BulkFavorites, L.S("history_bulkFavsLabel"), total, success == total, null,
            success == total ? null : L.Format("bulk_summaryFailuresFmt", total - success, total)) { Source = PurgeSource.Tray });
        var message = success == total
            ? (total == 1 ? L.S("tray_balloonBulkOkOne") : L.Format("tray_balloonBulkOkFmt", total))
            : L.Format("tray_balloonPartialBodyFmt", success, total);
        ShowBalloon(L.S("tray_balloonFavsPurgedTitle"), message);
    }

    private void ShowBalloon(string title, string message)
    {
        try
        {
            // H.NotifyIcon.WinUI 2.x exposes ShowNotification; wrap in try/catch so
            // a host that can't surface a balloon (policy-restricted, etc.) stays quiet
            // rather than bubbling an exception up through the Opening handler.
            _icon?.ShowNotification(title: title, message: message);
        }
        catch
        {
            // Silent fallback: the outcome still shows up inside the app next time it opens.
        }
    }

    private void ShowWindow()
    {
        if (_window is MainWindow main) main.BringToFront();
        else _window.Activate();
    }

    private void Quit()
    {
        Dispose();
        Application.Current.Exit();
    }

    public void Dispose()
    {
        _killSwitch.Changed -= OnStateChanged;
        if (_icon is not null)
        {
            _icon.TrayIcon.MessageWindow.KeyboardEventReceived -= OnTrayKeyboardEvent;
            _icon.TrayIcon.MessageWindow.MouseEventReceived -= OnTrayMouseEvent;
        }
        _rightClickFallback?.Stop();
        _icon?.Dispose();
        _icon = null;
    }
}
