using System;
using System.Linq;
using FlarePurge.Core.Localization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FlarePurge.App.Theming;

/// <summary>
/// The app's chosen theme and the UI language's reading direction, applied in
/// one place to the window content AND to every ContentDialog.
///
/// A ContentDialog is shown in a popup, outside the window's element tree, so
/// it does not inherit the root's RequestedTheme: with the app in dark mode on
/// a light Windows (or the reverse) dialogs came up light over a dark window,
/// and their code-built secondary text (resolved for the window's theme)
/// ended up light grey on white. Rather than every call site (app, tray, deep
/// links, the edition module, future dialogs) remembering to copy the theme,
/// an implicit ContentDialog style in the application resources carries the
/// window's RequestedTheme and FlowDirection; it is replaced whenever either
/// changes, so the next dialog opened uses the new values (one already open
/// keeps its own until closed).
/// </summary>
internal static class Appearance
{
    /// <summary>Right to left when the UI language is (Arabic, Hebrew).</summary>
    public static FlowDirection UiFlowDirection()
    {
        try
        {
            var ranked = Windows.Globalization.ApplicationLanguages.Languages.ToList();
            return TextDirection.IsRightToLeft(ranked) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        }
        catch
        {
            return FlowDirection.LeftToRight;
        }
    }

    public static ElementTheme ThemeFor(string themeMode) => themeMode switch
    {
        "light" => ElementTheme.Light,
        "dark" => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    /// <summary>
    /// Applies <paramref name="theme"/> to <paramref name="themeRoot"/>,
    /// <paramref name="flow"/> to <paramref name="flowRoot"/> (the title bar
    /// stays left to right, next to the caption buttons), and both to every
    /// ContentDialog opened from now on.
    /// </summary>
    public static void Apply(FrameworkElement themeRoot, FrameworkElement flowRoot, ElementTheme theme, FlowDirection flow)
    {
        themeRoot.RequestedTheme = theme;
        flowRoot.FlowDirection = flow;
        UpdateDialogStyle(theme, flow);
    }

    private static void UpdateDialogStyle(ElementTheme theme, FlowDirection flow)
    {
        var style = new Style(typeof(ContentDialog));
        // Default follows the application's theme, i.e. Windows', like the window.
        style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, theme));
        style.Setters.Add(new Setter(FrameworkElement.FlowDirectionProperty, flow));
        Application.Current.Resources[typeof(ContentDialog)] = style;
    }
}
