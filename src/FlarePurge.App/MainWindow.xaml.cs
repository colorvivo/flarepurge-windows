using System;
using FlarePurge.App.ViewModels;
using FlarePurge.App.Views;
using FlarePurge.Core.Auth;
using FlarePurge.Core.Status;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WinRT.Interop;

namespace FlarePurge.App;

public sealed partial class MainWindow : Window
{
    // U-1: these are DIPs (effective pixels). AppWindow.Resize takes physical
    // pixels, so at 200 % the window used to open at half its intended size,
    // with the detail pane cut off.
    private const int InitialWidthDip = 1120;
    private const int InitialHeightDip = 760;
    private const int MinimumWidthDip = 880;
    private const int MinimumHeightDip = 560;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    private double Scale()
    {
        try
        {
            var dpi = GetDpiForWindow(WindowNative.GetWindowHandle(this));
            return dpi == 0 ? 1.0 : dpi / 96.0;
        }
        catch
        {
            return 1.0;
        }
    }

    private SizeInt32 Physical(int widthDip, int heightDip, RectInt32? limit)
    {
        var scale = Scale();
        var w = (int)Math.Round(widthDip * scale);
        var h = (int)Math.Round(heightDip * scale);
        if (limit is { } area)
        {
            // Never larger than the work area (a small or very zoomed screen).
            w = Math.Min(w, area.Width);
            h = Math.Min(h, area.Height);
        }
        return new SizeInt32 { Width = w, Height = h };
    }

    private RectInt32? WorkArea()
    {
        try
        {
            return _appWindow is null
                ? null
                : DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        }
        catch
        {
            return null;
        }
    }

    public MainWindowViewModel ViewModel { get; }

    private MainShellView? _shell;

    /// <summary>The main screen, or null while the token wizard is showing.</summary>
    internal MainShellView? Shell => _shell;
    private AppWindow? _appWindow;
    private readonly KillSwitch _killSwitch;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _killSwitchTimer;

    public MainWindow()
    {
        ViewModel = App.Services.GetRequiredService<MainWindowViewModel>();
        _killSwitch = App.Services.GetRequiredService<KillSwitch>();
        InitializeComponent();

        Title = "FlarePurge";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        TrySetMicaBackdrop();

        ConfigureWindow();

        var store = App.Services.GetRequiredService<IAccountStore>();
        ApplyThemeMode(store.GetPreferences().ThemeMode);
        SettingsViewModel.ThemeChanged += ApplyThemeMode;

        if (store.GetActiveAccountId() is null)
            ShowTokenWizard();
        else
            ShowShell();

        StartKillSwitchMonitoring();
    }

    // W-05: the kill switch is no longer a one-shot read at launch. The shared
    // KillSwitch singleton is refreshed now, every RecheckInterval (4 h) while the
    // app lives (it can sit in the tray for weeks), and whenever the window is
    // activated or restored (rate-limited inside KillSwitch). A flip either way
    // swaps the window content; the tray and CacheService read the same state.
    private void StartKillSwitchMonitoring()
    {
        _killSwitch.Changed += OnKillSwitchChanged;
        Activated += OnWindowActivated;
        Closed += (_, _) =>
        {
            _killSwitch.Changed -= OnKillSwitchChanged;
            _killSwitchTimer?.Stop();
        };

        try
        {
            _killSwitchTimer = DispatcherQueue.CreateTimer();
            _killSwitchTimer.Interval = KillSwitch.RecheckInterval;
            _killSwitchTimer.IsRepeating = true;
            _killSwitchTimer.Tick += (_, _) => _ = RefreshKillSwitchAsync(force: true);
            _killSwitchTimer.Start();
        }
        catch
        {
            // No dispatcher timer (test host) — launch/activation checks still run.
        }

        _ = RefreshKillSwitchAsync(force: false); // first call always fetches
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
            _ = RefreshKillSwitchAsync(force: false);
    }

    private async System.Threading.Tasks.Task RefreshKillSwitchAsync(bool force)
    {
        try
        {
            await _killSwitch.RefreshAsync(force).ConfigureAwait(false);
        }
        catch
        {
            // Fail-open — already handled inside the service, but defense in depth.
        }
    }

    private void OnKillSwitchChanged(object? sender, EventArgs e)
        => DispatcherQueue.TryEnqueue(ApplyKillSwitchState);

    private void ApplyKillSwitchState()
    {
        if (_killSwitch.IsDisabled)
        {
            if (RootContent.Content is not KillSwitchView)
                RootContent.Content = new KillSwitchView();
            return;
        }

        // Re-enabled by the server: leave the kill-switch screen for wherever the
        // account state says the user belongs.
        if (RootContent.Content is KillSwitchView)
        {
            var store = App.Services.GetRequiredService<IAccountStore>();
            if (store.GetActiveAccountId() is null) ShowTokenWizard();
            else ShowShell();
        }
    }

    // Every navigation goes through here so nothing (a saved token, a tray
    // action, a cancelled wizard) can replace the kill-switch screen while the
    // app is disabled.
    private void SetRootContent(object content)
    {
        if (_killSwitch.IsDisabled)
        {
            if (RootContent.Content is not KillSwitchView)
                RootContent.Content = new KillSwitchView();
            return;
        }
        RootContent.Content = content;
    }

    // The UI language only changes on restart, so its direction is read once.
    private readonly FlowDirection _flow = Theming.Appearance.UiFlowDirection();

    private void ApplyThemeMode(string code)
    {
        // Theme on the whole window; reading direction on the content only (the
        // custom title bar keeps the icon and name next to the caption buttons'
        // opposite side, as Windows draws those left to right). Dialogs get both.
        if (Content is FrameworkElement fe)
            Theming.Appearance.Apply(fe, RootContent, Theming.Appearance.ThemeFor(code), _flow);
    }

    private void TrySetMicaBackdrop()
    {
        try
        {
            if (MicaController.IsSupported())
            {
                SystemBackdrop = new MicaBackdrop { Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.Base };
                return;
            }
            if (DesktopAcrylicController.IsSupported())
            {
                SystemBackdrop = new DesktopAcrylicBackdrop();
            }
        }
        catch
        {
            // Backdrop APIs unavailable — fall back to the opaque brush on the root Grid.
        }
    }

    private void ConfigureWindow()
    {
        try
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
            _appWindow = AppWindow.GetFromWindowId(windowId);

            var area = WorkArea();
            var size = Physical(InitialWidthDip, InitialHeightDip,
                area is { } a ? new RectInt32(a.X, a.Y, a.Width * 92 / 100, a.Height * 92 / 100) : null);
            _appWindow.Resize(size);
            if (area is { } wa)
                _appWindow.Move(new PointInt32(wa.X + (wa.Width - size.Width) / 2, wa.Y + (wa.Height - size.Height) / 2));
            _appWindow.Changed += OnAppWindowChanged;
            _appWindow.Closing += OnAppWindowClosing;
        }
        catch
        {
            // Windowing APIs are unavailable in some test hosts — let the
            // window render with the OS default size instead of crashing.
        }
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        try
        {
            var prefs = App.Services.GetRequiredService<IAccountStore>().GetPreferences();
            if (prefs.MinimizeToTray)
            {
                args.Cancel = true;
                sender.Hide();
            }
        }
        catch
        {
            // If we can't read preferences for any reason, let the close proceed.
        }
    }

    // Called from TrayIconController when user clicks "Open FlarePurge" or left-clicks the icon.
    // AppWindow.Show() is required because Activate() alone does not un-hide a window hidden via Hide().
    public void BringToFront()
    {
        try
        {
            _appWindow?.Show();
            // A minimized window stayed minimized after "Open" from the tray.
            if (_appWindow?.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p)
                p.Restore();
        }
        catch { }
        Activate();
        _ = RefreshKillSwitchAsync(force: false); // W-05: re-check on restore (rate-limited)
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidSizeChange) return;

        // Scaled with the DPI of the monitor the window is on now, and never
        // above the work area.
        var minimum = Physical(MinimumWidthDip, MinimumHeightDip, WorkArea());
        var current = sender.Size;
        if (current.Width >= minimum.Width && current.Height >= minimum.Height) return;

        sender.Resize(new SizeInt32
        {
            Width = Math.Max(current.Width, minimum.Width),
            Height = Math.Max(current.Height, minimum.Height),
        });
    }

    private void ShowTokenWizard()
    {
        var vm = App.Services.GetRequiredService<TokenWizardViewModel>();
        vm.TokenSaved += OnTokenSaved;
        SetRootContent(new TokenWizardView(vm));
    }

    private void ShowTokenWizardForAdd()
    {
        var vm = App.Services.GetRequiredService<TokenWizardViewModel>();
        vm.TokenSaved += OnTokenSavedFromAdd;
        var view = new TokenWizardView(vm) { CanCancel = true };
        view.CancelRequested += OnWizardCancelled;
        SetRootContent(view);
    }

    private void ShowShell()
    {
        if (_shell is null)
        {
            var zoneListVm = App.Services.GetRequiredService<ZoneListViewModel>();
            var store = App.Services.GetRequiredService<IAccountStore>();
            var keychain = App.Services.GetRequiredService<IKeychainProvider>();
            _shell = new MainShellView(zoneListVm, store, keychain);
            _shell.AddAccountRequested += OnAddAccountRequested;
            _shell.SignedOutOfAll += OnSignedOutOfAll;
        }
        SetRootContent(_shell);
    }

    private void OnTokenSaved(object? sender, EventArgs e)
    {
        if (sender is TokenWizardViewModel vm) vm.TokenSaved -= OnTokenSaved;
        DispatcherQueue.TryEnqueue(ShowShell);
    }

    private void OnSignedOutOfAll(object? sender, EventArgs e)
    {
        if (_shell is not null)
        {
            _shell.AddAccountRequested -= OnAddAccountRequested;
            _shell.SignedOutOfAll -= OnSignedOutOfAll;
        }
        _shell = null;
        DispatcherQueue.TryEnqueue(ShowTokenWizard);
    }

    private void OnAddAccountRequested(object? sender, EventArgs e)
        => DispatcherQueue.TryEnqueue(ShowTokenWizardForAdd);

    // Called by TrayIconController after a tray action mutates the account store.
    public void RefreshAfterStoreChange()
    {
        var store = App.Services.GetRequiredService<IAccountStore>();
        if (store.GetActiveAccountId() is null)
        {
            // last account was removed via tray — bail to wizard.
            if (_shell is not null)
            {
                _shell.AddAccountRequested -= OnAddAccountRequested;
                _shell.SignedOutOfAll -= OnSignedOutOfAll;
                _shell = null;
            }
            DispatcherQueue.TryEnqueue(ShowTokenWizard);
            return;
        }

        if (_shell is null)
        {
            DispatcherQueue.TryEnqueue(ShowShell);
            return;
        }

        DispatcherQueue.TryEnqueue(_shell.RefreshAfterStoreChange);
    }

    private void OnTokenSavedFromAdd(object? sender, EventArgs e)
    {
        if (sender is TokenWizardViewModel vm) vm.TokenSaved -= OnTokenSavedFromAdd;
        // Account list changed: refresh the shell so it picks up the new active account.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_shell is null)
                ShowShell();
            else
            {
                SetRootContent(_shell);
                _shell.RefreshAfterStoreChange();
            }
        });
    }

    private void OnWizardCancelled(object? sender, EventArgs e)
    {
        if (sender is TokenWizardView view)
            view.CancelRequested -= OnWizardCancelled;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_shell is null) ShowShell();
            else SetRootContent(_shell);
        });
    }
}
