using System;
using System.Threading.Tasks;
using FlarePurge.App.Localization;
using FlarePurge.App.ViewModels;
using FlarePurge.Core.Auth;
using FlarePurge.Core.Edition;
using FlarePurge.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FlarePurge.App.Views;

public sealed partial class ZoneDetailView : UserControl
{
    public ZoneDetailViewModel ViewModel { get; }

    public event EventHandler? BackRequested;

    private readonly DispatcherTimer _devModeTimer = new() { Interval = TimeSpan.FromSeconds(30) };

    public ZoneDetailView(ZoneDetailViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        AddEditionPurgeModes();

        // V1: keep "… left" current; the banner hides itself when Development Mode ends.
        _devModeTimer.Tick += (_, _) => ViewModel.RefreshDevMode();
        Loaded += (_, _) => { if (ViewModel.IsDevModeOn) _devModeTimer.Start(); };
        Unloaded += (_, _) => _devModeTimer.Stop();

        // F6: announce the first line of a wait (not every tick of the countdown).
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ZoneDetailViewModel.IsWaiting) && ViewModel.IsWaiting)
                Announce(WaitText, ViewModel.WaitMessage);
        };
    }

    private static void Announce(UIElement element, string message)
    {
        var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(element)
            ?? Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(element);
        peer?.RaiseNotificationEvent(
            Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.Other,
            Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.ImportantMostRecent,
            message, "FlarePurgeRateLimitWait");
    }

    /// <summary>R1: opens the selective purge with <paramref name="url"/> already filled in.</summary>
    public void StartSelectivePurge(string url, FlarePurge.Core.Purge.PurgeSource source = FlarePurge.Core.Purge.PurgeSource.App)
    {
        void Run() => Safe.Fire(XamlRoot, () => OpenSelectiveAsync(url, source));
        if (IsLoaded) { Run(); return; }
        void OnLoaded(object s, RoutedEventArgs e) { Loaded -= OnLoaded; Run(); }
        Loaded += OnLoaded;
    }

    // Edition seam: extra purge modes and cards for this zone. The free edition adds none.
    private void AddEditionPurgeModes()
    {
        var context = new SlotContext
        {
            ZoneId = ViewModel.Zone.Id,
            ZoneName = ViewModel.Zone.Name,
            ReportResult = (message, success) => ViewModel.SetExternalResult(message, success),
            SetBusy = busy => ViewModel.IsPurging = busy,
            ConfirmZoneWide = ConfirmZoneWideAsync,
        };
        var edition = App.Services.GetRequiredService<IEdition>();
        foreach (var c in edition.Contributions(Slot.PurgeModes))
        {
            if (c.Create(context) is UIElement element) EditionPurgeModesHost.Children.Add(element);
        }
        foreach (var c in edition.Contributions(Slot.ZoneDetailActions))
        {
            if (c.Create(context) is UIElement element) EditionZoneActionsHost.Children.Add(element);
        }
    }

    // Same dialog and same setting as "Purge everything".
    private async Task<bool> ConfirmZoneWideAsync(string title, string body, string primaryLabel)
    {
        var prefs = App.Services.GetRequiredService<IAccountStore>().GetPreferences();
        if (!prefs.ConfirmPurgeEverything) return true;
        return await AppDialogs.ShowPurgeConfirmAsync(XamlRoot, title, body, primaryLabel).ConfigureAwait(true);
    }

    public static Visibility BoolToVis(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>R5: the zone's Caching › Configuration page in Cloudflare's dashboard.</summary>
    public static Uri DashboardUri(ZoneDisplayItem zone)
        => new(FlarePurge.Core.Links.DeepLinkParser.DashboardCachingUrl(zone.CloudflareAccountId, zone.Name));

    public static string AccountSubtitle(ZoneDisplayItem zone)
        => string.IsNullOrEmpty(zone.AccountName) ? string.Empty : L.Format("mac_zoneDetail_accountOwned", zone.AccountName);

    private void OnEscape(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        if (ViewModel.IsPurging) return;
        args.Handled = true;
        BackRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnPurgeEverythingClick(object sender, RoutedEventArgs e)
        => Safe.Fire(XamlRoot, PurgeEverythingAsync);

    private void OnCtrlShiftP(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!ViewModel.IsIdle) return;
        args.Handled = true;
        Safe.Fire(XamlRoot, PurgeEverythingAsync);
    }

    private async Task PurgeEverythingAsync()
    {
        var prefs = App.Services.GetRequiredService<IAccountStore>().GetPreferences();
        if (prefs.ConfirmPurgeEverything)
        {
            var confirmed = await AppDialogs.ShowPurgeConfirmAsync(
                XamlRoot,
                L.Format("purgeConfirm_titleFmt", ViewModel.Zone.Name),
                L.S("purgeConfirm_bodyLong"),
                L.S("mac_purge_cta_all")).ConfigureAwait(true);
            if (!confirmed) return;
        }
        await ViewModel.PurgeEverythingCommand.ExecuteAsync(null);
    }

    private void OnSelectivePurgeClick(object sender, RoutedEventArgs e)
        => Safe.Fire(XamlRoot, () => OpenSelectiveAsync(null));

    private async Task OpenSelectiveAsync(string? initialUrl, FlarePurge.Core.Purge.PurgeSource source = FlarePurge.Core.Purge.PurgeSource.App)
    {
        if (!ViewModel.IsIdle) return;
        var cache = App.Services.GetRequiredService<ICacheService>();
        var result = await AppDialogs.ShowSelectivePurgeAsync(XamlRoot, ViewModel.Zone, cache, initialUrl, source).ConfigureAwait(true);
        if (result is null) return;

        // X4: carry the real success flag — a failed selective purge was being
        // painted as a success banner (SetExternalResult defaulted to true).
        ViewModel.SetExternalResult(result.Message, result.Success);
    }
}
