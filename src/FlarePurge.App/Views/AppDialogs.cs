using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using FlarePurge.App.Localization;
using FlarePurge.App.ViewModels;
using FlarePurge.Core.Api;
using FlarePurge.Core.Auth;
using FlarePurge.Core.Purge;
using FlarePurge.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

using FlarePurge.App.Theming;

namespace FlarePurge.App.Views;

internal static class AppDialogs
{
    public static async Task<bool> ShowPurgeConfirmAsync(
        XamlRoot root,
        string title,
        string description,
        string? primaryLabel = null)
    {
        primaryLabel ??= L.S("action_confirm");
        var tcs = new TaskCompletionSource<bool>();

        var content = new StackPanel
        {
            Spacing = 14,
            MinWidth = 340,
            MaxWidth = 380,
            Padding = new Thickness(4, 8, 4, 4),
        };

        var halo = new Border
        {
            Width = 64,
            Height = 64,
            CornerRadius = new CornerRadius(32),
            Background = ThemeBrush(root, "FPAccentSubtleBrush") ?? new SolidColorBrush(Colors.Transparent),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new FontIcon
            {
                Glyph = "", // flame
                FontSize = 30,
                Foreground = ThemeBrush(root, "FPAccentTextBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        content.Children.Add(halo);

        content.Children.Add(new TextBlock
        {
            Text = title,
            Style = TryStyle("FPH3Style"),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        content.Children.Add(new TextBlock
        {
            Text = description,
            Style = TryStyle("FPBodyStyle"),
            Foreground = ThemeBrush(root, "FPTextSecondaryBrush"),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        // Pill "NO SE PUEDE DESHACER"
        var pillContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        pillContent.Children.Add(new FontIcon
        {
            Glyph = "", // warning
            FontSize = 10,
            Foreground = ThemeBrush(root, "FPAccentTextBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        pillContent.Children.Add(new TextBlock
        {
            Text = L.S("pill_undoable"),
            Style = TryStyle("FPPillTextStyle"),
            Foreground = ThemeBrush(root, "FPAccentTextBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var pill = new Border
        {
            Padding = new Thickness(10, 4, 10, 4),
            CornerRadius = new CornerRadius(999),
            Background = ThemeBrush(root, "FPAccentSubtleBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = pillContent,
        };
        content.Children.Add(pill);

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Content = content,
            PrimaryButtonText = primaryLabel,
            CloseButtonText = L.S("action_cancel"),
            // U-2: a destructive confirmation must not purge on Enter. With no
            // default button, Enter activates whatever has focus, and focus
            // starts on Cancel.
            DefaultButton = ContentDialogButton.None,
        };
        // A-8: the title is a TextBlock inside Content, so give the dialog a name.
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dialog, title);
        FocusCloseButtonOnOpen(dialog);

        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary;
    }

    public static async Task<SettingsDialogResult> ShowSettingsAsync(XamlRoot root)
    {
        var vm = App.Services.GetRequiredService<SettingsViewModel>();
        var view = new SettingsView(vm) { IsModalChild = true };
        var outcome = new SettingsDialogResult();

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = L.S("settings_title"),
            Content = view,
            CloseButtonText = L.S("action_done"),
            DefaultButton = ContentDialogButton.Close,
        };
        // Widen beyond the default ~548px cap so the tab content doesn't clip combo boxes / toggles.
        dialog.Resources["ContentDialogMaxWidth"] = 720.0;
        dialog.Resources["ContentDialogMinWidth"] = 640.0;

        var style = Application.Current.Resources["FPAccentButtonStyle"] as Style;
        if (style is not null) dialog.CloseButtonStyle = style;

        // Esc is left to the ContentDialog (it closes like "Done"). The views used
        // to carry their own Escape accelerator that marked the key handled and
        // raised an event nobody listened to, so Esc did nothing (U-15).
        view.AddAccountRequested += (_, _) => { outcome.AddAccount = true; dialog.Hide(); };
        view.AccountsChanged += (_, _) => { outcome.AccountsChanged = true; };
        // The theme is picked inside this dialog: it follows at once, like the window.
        void OnThemeChanged(string code) => dialog.RequestedTheme = Theming.Appearance.ThemeFor(code);
        SettingsViewModel.ThemeChanged += OnThemeChanged;

        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            SettingsViewModel.ThemeChanged -= OnThemeChanged;
        }
        return outcome;
    }

    public static async Task ShowAboutAsync(XamlRoot root)
    {
        var vm = App.Services.GetRequiredService<AboutViewModel>();
        var view = new AboutView(vm) { IsModalChild = true };

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Content = view,
            CloseButtonText = L.S("action_done"),
        };
        await dialog.ShowAsync();
    }

    public static async Task<SelectivePurgeResult?> ShowSelectivePurgeAsync(
        XamlRoot root,
        ZoneDisplayItem zone,
        ICacheService cache,
        string? initialUrl = null,
        PurgeSource source = PurgeSource.App)
    {
        var tcs = new TaskCompletionSource<SelectivePurgeResult?>();

        var pivot = new Pivot
        {
            MinWidth = 460,
            MinHeight = 220,
        };

        var urlInput = new TextBox
        {
            PlaceholderText = "https://example.com/page\nhttps://example.com/image.png",
            // URLs and host names read left to right in every language.
            FlowDirection = FlowDirection.LeftToRight,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = (FontFamily)Application.Current.Resources["FPFontMono"],
            MinHeight = 120,
            MaxHeight = 200,
        };
        var urlHint = new TextBlock
        {
            Text = L.S("selective_urlHint"),
            Style = TryStyle("FPCaptionStyle"),
            Foreground = ThemeBrush(root, "FPTextSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
        };
        var urlCounter = new TextBlock
        {
            Text = L.Format("selective_urlCounterFmt", 0),
            Style = TryStyle("FPMonoSmallStyle"),
            Foreground = ThemeBrush(root, "FPTextTertiaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        // R1 inside the selective purge: URLs whose host is not in this zone.
        var outsideBar = new InfoBar
        {
            Severity = InfoBarSeverity.Warning,
            IsClosable = false,
            IsOpen = false,
        };
        void UpdateUrlInfo()
        {
            var lines = SplitLines(urlInput.Text);
            var n = lines.Length;
            urlCounter.Text = L.Format("selective_urlCounterFmt", n);
            // Over one request's worth: still fine (sent in several), shown in orange.
            urlCounter.Foreground = n > PurgeBatchRunner.MaxItemsPerRequest
                ? ThemeBrush(root, "FPAccentTextBrush")
                : ThemeBrush(root, "FPTextTertiaryBrush");
            var outside = UrlsOutsideZone(lines, zone.Name);
            outsideBar.IsOpen = outside.Count > 0;
            if (outside.Count > 0)
                outsideBar.Message = L.Format("selective_urlsOutsideZoneFmt", outside.Count, zone.Name, outside[0]);
        }
        urlInput.TextChanged += (_, _) => UpdateUrlInfo();
        var urlHeaderRow = new Grid();
        urlHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        urlHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(urlHint, 0);
        Grid.SetColumn(urlCounter, 1);
        urlHeaderRow.Children.Add(urlHint);
        urlHeaderRow.Children.Add(urlCounter);

        var urlsPanel = new StackPanel { Spacing = 8 };
        urlsPanel.Children.Add(urlHeaderRow);
        urlsPanel.Children.Add(urlInput);
        urlsPanel.Children.Add(outsideBar);
        if (!string.IsNullOrEmpty(initialUrl))
        {
            urlInput.Text = initialUrl;
            UpdateUrlInfo();
        }
        pivot.Items.Add(new PivotItem { Header = L.S("selective_tagUrls"), Content = urlsPanel });

        var hostInput = new TextBox
        {
            PlaceholderText = "cdn.example.com\nstatic.example.com",
            // URLs and host names read left to right in every language.
            FlowDirection = FlowDirection.LeftToRight,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = (FontFamily)Application.Current.Resources["FPFontMono"],
            MinHeight = 120,
            MaxHeight = 200,
        };
        var hostHint = new TextBlock
        {
            Text = L.S("selective_hostHint"),
            Style = TryStyle("FPCaptionStyle"),
            Foreground = ThemeBrush(root, "FPTextSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
        };
        var hostsPanel = new StackPanel { Spacing = 8 };
        hostsPanel.Children.Add(hostHint);
        hostsPanel.Children.Add(hostInput);
        pivot.Items.Add(new PivotItem { Header = L.S("selective_tagHosts"), Content = hostsPanel });

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(urlInput, L.S("selective_tagUrls"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(hostInput, L.S("selective_tagHosts"));

        // U-6: errors are shown inside the dialog and the dialog stays open, so
        // nothing that was pasted is lost. It used to close and report the error
        // in the detail pane, with the text gone.
        var errorBar = new InfoBar
        {
            Severity = InfoBarSeverity.Error,
            IsClosable = false,
            IsOpen = false,
        };
        // F6: countdown while Cloudflare's rate limit makes the purge wait, with Cancel.
        // Replaced after a cancel, so the user can fix the list and send again.
        var run = new CancellationTokenSource();
        var cancelWait = new Button { Content = L.S("action_cancel") };
        cancelWait.Click += (_, _) => run.Cancel();
        var waitBar = new InfoBar
        {
            Severity = InfoBarSeverity.Informational,
            IsClosable = false,
            IsOpen = false,
            ActionButton = cancelWait,
        };
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(errorBar);
        body.Children.Add(waitBar);
        body.Children.Add(pivot);

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = L.Format("selective_dialogTitleFmt", zone.Name),
            Content = body,
            PrimaryButtonText = L.S("selective_purgeCta"),
            CloseButtonText = L.S("action_cancel"),
            DefaultButton = ContentDialogButton.None,
        };
        var accent = Application.Current.Resources["FPAccentButtonStyle"] as Style;
        if (accent is not null) dialog.PrimaryButtonStyle = accent;

        SelectivePurgeResult? success = null;
        // Closing the dialog stops a purge that is waiting on the rate limit.
        dialog.Closing += (_, _) => run.Cancel();
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            dialog.IsPrimaryButtonEnabled = false;
            errorBar.IsOpen = false;
            var urlsMode = pivot.SelectedIndex == 0;
            var progress = new Progress<PurgeProgress>(p =>
            {
                var text = ViewModels.PurgeText.Waiting(p);
                var opening = text is not null && !waitBar.IsOpen;
                waitBar.IsOpen = text is not null;
                if (text is null) return;
                waitBar.Title = text;
                waitBar.Message = L.S("rateLimit_hint");
                if (opening) AnnounceError(waitBar, text);
            });
            try
            {
                var attempt = await RunSelectivePurgeAsync(
                    zone, cache, urlsMode, urlInput.Text, hostInput.Text, run.Token, progress, source).ConfigureAwait(true);
                if (attempt.Success)
                {
                    success = attempt;
                }
                else
                {
                    args.Cancel = true;
                    // What did not go through stays in the box, ready to send again.
                    if (attempt.Pending is { Count: > 0 } pending)
                    {
                        var text = string.Join("\r\n", pending);
                        if (urlsMode) urlInput.Text = text; else hostInput.Text = text;
                    }
                    errorBar.Message = attempt.Message;
                    errorBar.IsOpen = true;
                    AnnounceError(errorBar, attempt.Message);
                }
            }
            finally
            {
                waitBar.IsOpen = false;
                if (run.IsCancellationRequested)
                {
                    run.Dispose();
                    run = new CancellationTokenSource();
                }
                dialog.IsPrimaryButtonEnabled = true;
                deferral.Complete();
            }
        };

        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            run.Dispose();
        }
        return success;
    }

    private static void AnnounceError(UIElement element, string message)
    {
        var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(element)
            ?? Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(element);
        peer?.RaiseNotificationEvent(
            Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.Other,
            Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.ImportantMostRecent,
            message, "FlarePurgeSelectiveError");
    }

    /// <summary>
    /// ContentDialog gives focus to its first button (the destructive one) after
    /// Opened, whatever DefaultButton says, so Enter purged. Move focus to the
    /// template's CloseButton once that has happened.
    /// </summary>
    internal static void FocusCloseButtonOnOpen(ContentDialog dialog)
    {
        dialog.Opened += async (_, _) =>
        {
            // ContentDialog moves focus to its first button after Opened; a
            // queued callback still ran before that, so wait a beat.
            await Task.Delay(120).ConfigureAwait(true);
            {
                // The template lives in the dialog's popup, not under the dialog.
                Button? close = FindNamed<Button>(dialog, "CloseButton");
                if (close is null && dialog.XamlRoot is { } xr)
                {
                    foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xr))
                    {
                        if (popup.Child is { } child && (close = FindNamed<Button>(child, "CloseButton")) is not null)
                            break;
                    }
                }
                close?.Focus(FocusState.Programmatic);
            }
        };
    }

    private static T? FindNamed<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t && t.Name == name) return t;
            if (FindNamed<T>(child, name) is { } found) return found;
        }
        return null;
    }

    private static async Task<SelectivePurgeResult> RunSelectivePurgeAsync(
        ZoneDisplayItem zone, ICacheService cache, bool urlsMode, string urlText, string hostText,
        CancellationToken ct, IProgress<PurgeProgress> progress, PurgeSource source = PurgeSource.App)
    {
        var history = App.Services.GetRequiredService<IPurgeHistoryStore>();
        var kind = urlsMode ? PurgeKind.Urls : PurgeKind.Hosts;
        var items = SplitLines(urlsMode ? urlText : hostText);
        if (items.Length == 0)
            return new SelectivePurgeResult(false, L.S(urlsMode ? "selective_urlsEmptyError" : "selective_hostsEmptyError"));
        try
        {
            // F7: requests of 100; F6: rate limits wait (progress) instead of failing.
            var batch = urlsMode
                ? await cache.PurgeUrlsAsync(zone.Id, items, ct, progress).ConfigureAwait(true)
                : await cache.PurgeHostsAsync(zone.Id, items, ct, progress).ConfigureAwait(true);
            if (batch.IsFullSuccess)
            {
                history.Record(new PurgeHistoryEntry(
                    DateTimeOffset.Now, kind, zone.Name, items.Length, true, batch.FirstPurgeId, null) { Source = source });
                var id = batch.FirstPurgeId ?? string.Empty;
                var successMsg = !urlsMode
                    ? L.Format("selective_successHostsFmt", id)
                    : items.Length == 1
                        ? L.Format("selective_successUrlOne", id)
                        : L.Format("selective_successUrlsFmt", items.Length, id);
                return new SelectivePurgeResult(true, successMsg);
            }

            var pending = batch.PendingItems;
            var kept = L.Format("selective_pendingKeptFmt", pending.Count);
            string message;
            if (batch.Cancelled)
            {
                message = L.S("rateLimit_cancelled") + " " + kept;
            }
            else
            {
                var err = batch.FirstFailure?.UserMessage ?? L.S("selective_partialDefaultErr");
                message = (batch.Chunks.Count > 1
                    ? L.Format("selective_partialFailFmt", batch.SuccessCount, batch.Chunks.Count, err)
                    : err) + " " + kept;
            }
            // Recorded unless nothing was sent and the user cancelled.
            if (!batch.Cancelled || batch.SuccessCount > 0)
            {
                history.Record(new PurgeHistoryEntry(
                    DateTimeOffset.Now, kind, zone.Name, batch.PurgedItemCount, false, batch.FirstPurgeId,
                    batch.Cancelled ? L.S("rateLimit_cancelled") : batch.FirstFailure?.UserMessage) { Source = source });
            }
            return new SelectivePurgeResult(false, message, pending);
        }
        catch (CloudflareApiException ex)
        {
            history.Record(new PurgeHistoryEntry(
                DateTimeOffset.Now, kind, zone.Name, 0, false, null, ex.Error.UserMessage) { Source = source });
            return new SelectivePurgeResult(false, ex.Error.UserMessage);
        }
    }

    /// <summary>The pasted URLs whose host is not <paramref name="zoneName"/> or one of its subdomains.</summary>
    internal static IReadOnlyList<string> UrlsOutsideZone(IReadOnlyList<string> lines, string zoneName)
    {
        var zone = Core.Models.ZoneLookup.NormalizeHost(zoneName);
        var outside = new List<string>();
        if (zone is null) return outside;
        foreach (var line in lines)
        {
            var address = Core.Models.ZoneLookup.Parse(line);
            if (address is not null && !Core.Models.ZoneLookup.IsSameOrSubdomain(address.Host, zone))
                outside.Add(line);
        }
        return outside;
    }

    public static async Task ShowHistoryAsync(XamlRoot root)
    {
        var store = App.Services.GetRequiredService<IPurgeHistoryStore>();
        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.None,
            MinWidth = 540,
            MaxHeight = 380,
        };
        PopulateHistoryList(list, store, root);

        // C5: the store raises Changed from purge worker threads. Marshal to the UI
        // thread, and — crucially — unsubscribe when the dialog closes. The previous
        // code never detached this handler, so every history-open leaked its ListView
        // (and the closure) for the app's lifetime, and stale closures kept firing.
        void OnHistoryChanged(object? sender, EventArgs e)
            => root.Content?.DispatcherQueue?.TryEnqueue(() => PopulateHistoryList(list, store, root));
        store.Changed += OnHistoryChanged;

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = L.S("history_dialogTitle"),
            Content = list,
            PrimaryButtonText = L.S("history_clearCta"),
            CloseButtonText = L.S("action_done"),
            DefaultButton = ContentDialogButton.Close,
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            store.Clear();
        };
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            store.Changed -= OnHistoryChanged;
        }
    }

    private static void PopulateHistoryList(ListView list, IPurgeHistoryStore store, XamlRoot root)
    {
        list.Items.Clear();
        var entries = store.GetAll();
        if (entries.Count == 0)
        {
            list.Items.Add(new TextBlock
            {
                Text = L.S("history_sessionEmpty"),
                Style = TryStyle("FPCaptionStyle"),
                Margin = new Thickness(12),
            });
            return;
        }

        foreach (var entry in entries)
        {
            var row = new Grid { Padding = new Thickness(8, 6, 8, 6), ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var statusDot = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 8, Height = 8,
                Fill = ThemeBrush(root, entry.Success ? "FPSuccessBrush" : "FPDangerBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(statusDot, 0);

            var stack = new StackPanel { Spacing = 2 };
            var title = new TextBlock
            {
                Text = DescribeEntry(entry),
                Style = TryStyle("FPBodyStyle"),
            };
            var captionText = entry.Success
                ? (entry.PurgeId is null ? "OK" : $"ID: {entry.PurgeId}")
                : (entry.ErrorMessage ?? "error");
            if (SourceLabel(entry.Source) is { } from) captionText = from + " · " + captionText;
            var caption = new TextBlock
            {
                Text = captionText,
                Style = TryStyle("FPCaptionStyle"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            };
            stack.Children.Add(title);
            stack.Children.Add(caption);
            Grid.SetColumn(stack, 1);

            var time = new TextBlock
            {
                // The history now outlives the session: older entries show their date.
                Text = HistoryTime(entry.Timestamp),
                Style = TryStyle("FPMonoSmallStyle"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(time, 2);

            row.Children.Add(statusDot);
            row.Children.Add(stack);
            row.Children.Add(time);
            list.Items.Insert(0, row); // newest first
        }
    }

    /// <summary>Where a purge came from, when not from the app's own screens.</summary>
    internal static string? SourceLabel(PurgeSource source) => source switch
    {
        PurgeSource.Tray => L.S("history_sourceTray"),
        PurgeSource.DeepLink => L.S("history_sourceLink"),
        PurgeSource.Share => L.S("history_sourceShare"),
        PurgeSource.JumpList => L.S("history_sourceJumpList"),
        _ => null,
    };

    private static string HistoryTime(DateTimeOffset timestamp)
    {
        var local = timestamp.ToLocalTime();
        return local.Date == DateTimeOffset.Now.Date
            ? local.ToString("HH:mm:ss", CultureInfo.CurrentCulture)
            : local.ToString("g", CultureInfo.CurrentCulture);
    }

    private static string DescribeEntry(PurgeHistoryEntry e) => e.Description ?? e.Kind switch
    {
        PurgeKind.Everything => L.Format("history_entryEverythingFmt", e.ZoneOrAccount),
        PurgeKind.Urls => e.Count == 1
            ? L.Format("history_entryUrlOneFmt", e.ZoneOrAccount)
            : L.Format("history_entryUrlsFmt", e.Count, e.ZoneOrAccount),
        PurgeKind.Hosts => e.Count == 1
            ? L.Format("history_entryHostOneFmt", e.ZoneOrAccount)
            : L.Format("history_entryHostsFmt", e.Count, e.ZoneOrAccount),
        PurgeKind.BulkFavorites => L.Format("history_entryBulkFavsFmt", e.Count),
        PurgeKind.BulkAccount => L.Format("history_entryBulkAccountFmt", e.ZoneOrAccount, e.Count),
        _ => e.ZoneOrAccount,
    };

    private static string[] SplitLines(string? input)
        => string.IsNullOrWhiteSpace(input)
            ? Array.Empty<string>()
            : input.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static Brush? ThemeBrush(XamlRoot root, string key) => ThemeBrushes.Get(root, key);

    private static Style? TryStyle(string key)
    {
        if (Application.Current.Resources.TryGetValue(key, out var value))
            return value as Style;
        return null;
    }
}

internal sealed record SelectivePurgeResult(bool Success, string Message, IReadOnlyList<string>? Pending = null);

internal sealed class SettingsDialogResult
{
    public bool AddAccount { get; set; }
    public bool AccountsChanged { get; set; }
}
