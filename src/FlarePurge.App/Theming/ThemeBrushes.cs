using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace FlarePurge.App.Theming;

/// <summary>
/// Resolves an FP brush from code for the theme an element is actually showing.
/// The FP tokens live in a merged dictionary (Themes/Colors.xaml), so looking
/// only at Application.Current.Resources.ThemeDictionaries found nothing and
/// every coloured part of the code-built dialogs fell back to null (U-16).
/// In a contrast theme the HighContrast dictionary wins (A-1).
/// </summary>
internal static class ThemeBrushes
{
    private static readonly AccessibilitySettings Accessibility = new();

    public static Brush? Get(FrameworkElement? element, string key)
    {
        var theme = Accessibility.HighContrast
            ? "HighContrast"
            : element?.ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
        return Find(Application.Current.Resources, theme, key);
    }

    public static Brush? Get(XamlRoot? root, string key)
        => Get(root?.Content as FrameworkElement, key);

    private static Brush? Find(ResourceDictionary dict, string theme, string key)
    {
        if (dict.ThemeDictionaries.TryGetValue(theme, out var td)
            && td is ResourceDictionary rd
            && rd.TryGetValue(key, out var value)
            && value is Brush brush)
        {
            return brush;
        }
        foreach (var merged in dict.MergedDictionaries)
        {
            if (Find(merged, theme, key) is { } found) return found;
        }
        return null;
    }
}
