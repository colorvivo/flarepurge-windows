using System.Threading.Tasks;
using FlarePurge.App.Localization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace FlarePurge.App.Views;

/// <summary>
/// Inline confirmation anchored to the control that asked for it. Used where a
/// ContentDialog can't be: WinUI shows one ContentDialog at a time, and the
/// account list in Settings already lives inside one.
/// </summary>
internal static class ConfirmFlyout
{
    public static Task<bool> ShowAsync(FrameworkElement anchor, string title, string body, string cta)
    {
        var tcs = new TaskCompletionSource<bool>();
        var panel = new StackPanel { Spacing = 12, MaxWidth = 320 };
        var heading = new TextBlock
        {
            Text = title,
            TextWrapping = TextWrapping.Wrap,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(
            heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        panel.Children.Add(heading);
        panel.Children.Add(new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var confirm = new Button { Content = cta };
        var cancel = new Button { Content = L.S("action_cancel") };
        buttons.Children.Add(confirm);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);

        var flyout = new Flyout { Content = panel, Placement = FlyoutPlacementMode.Bottom };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(panel, title);
        confirm.Click += (_, _) => { tcs.TrySetResult(true); flyout.Hide(); };
        cancel.Click += (_, _) => { tcs.TrySetResult(false); flyout.Hide(); };
        flyout.Closed += (_, _) => tcs.TrySetResult(false);
        // Destructive: focus starts on Cancel, so Enter or Space never removes.
        flyout.Opened += (_, _) => cancel.Focus(FocusState.Programmatic);
        flyout.ShowAt(anchor);
        return tcs.Task;
    }
}
