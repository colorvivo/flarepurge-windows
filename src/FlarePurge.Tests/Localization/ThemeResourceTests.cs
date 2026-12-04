using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Localization;

/// <summary>
/// Themes/Colors.xaml: a {ThemeResource} key missing from one theme dictionary
/// crashes the window on launch in that theme (seen in the VM with a contrast
/// theme: "Cannot find a Resource with the Name/Key FPTextTertiaryBrush").
/// </summary>
public class ThemeResourceTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly string AppDir = FindAppDir();

    private static string FindAppDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "FlarePurge.App", "Themes")))
            dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("repo root"), "src", "FlarePurge.App");
    }

    private static Dictionary<string, XElement> ThemeDictionaries()
        => XDocument.Load(Path.Combine(AppDir, "Themes", "Colors.xaml")).Descendants()
            .Where(e => e.Name.LocalName == "ResourceDictionary" && e.Attribute(X + "Key") is not null)
            .ToDictionary(e => (string)e.Attribute(X + "Key")!, e => e);

    private static HashSet<string> Keys(XElement dict, Func<XElement, bool> filter)
        => dict.Elements().Where(filter).Select(e => (string)e.Attribute(X + "Key")!).ToHashSet();

    [Fact]
    public void EveryBrushExistsInLightDarkAndHighContrast()
    {
        var themes = ThemeDictionaries();
        themes.Keys.Should().BeEquivalentTo("Light", "Dark", "HighContrast");
        var light = Keys(themes["Light"], e => e.Name.LocalName == "SolidColorBrush");
        Keys(themes["Dark"], e => e.Name.LocalName == "SolidColorBrush").Should().BeEquivalentTo(light);
        Keys(themes["HighContrast"], _ => true).Should().BeEquivalentTo(light);
    }

    [Fact]
    public void XamlOnlyUsesThemeKeysThatEveryThemeDefines()
    {
        var hc = Keys(ThemeDictionaries()["HighContrast"], _ => true);
        var used = Directory.GetFiles(AppDir, "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.EndsWith("Colors.xaml"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"\{ThemeResource (FP\w+)\}").Select(m => m.Groups[1].Value))
            .ToHashSet();
        used.Except(hc).Should().BeEmpty("a ThemeResource missing from HighContrast crashes the window in a contrast theme");
    }

    [Fact]
    public void AccentButtonStyleUsesTheBrandBrushes()
    {
        var app = File.ReadAllText(Path.Combine(AppDir, "App.xaml"));
        var style = Regex.Match(app, @"<Style x:Key=""FPAccentButtonStyle"".*?</Style>", RegexOptions.Singleline).Value;
        style.Should().NotBeEmpty();
        foreach (var key in new[] { "FPAccentBrush", "FPTextOnAccentBrush", "FPAccentButtonHoverBrush", "FPAccentButtonPressedBrush" })
            style.Should().Contain($"{{ThemeResource {key}}}");
        // Only the Disabled state may fall back to WinUI's accent keys.
        Regex.Matches(style, @"\{ThemeResource (AccentButton\w+)\}").Select(m => m.Groups[1].Value)
            .Should().OnlyContain(k => k.EndsWith("Disabled"));
    }

    [Fact]
    public void AccentButtonTemplateKeepsWinUisPartsAndStates()
    {
        // The template is a copy of WinUI's AccentButtonStyle (identical in
        // Windows App SDK 1.6 and 2.7). If a future WinUI renames a part or a
        // visual state, re-copy the template and update this list.
        var app = File.ReadAllText(Path.Combine(AppDir, "App.xaml"));
        var style = Regex.Match(app, @"<Style x:Key=""FPAccentButtonStyle"".*?</Style>", RegexOptions.Singleline).Value;
        Regex.Matches(style, @"x:Name=""(\w+)""").Select(m => m.Groups[1].Value)
            .Should().BeEquivalentTo(["ContentPresenter", "CommonStates", "Normal", "PointerOver", "Pressed", "Disabled"]);
    }

    [Fact]
    public void NoViewUsesWinUisAccentButtonStyleDirectly()
    {
        // WinUI's AccentButtonStyle ignores the app's overrides and paints the
        // system accent (blue); FPAccentButtonStyle is the orange one.
        var offenders = Directory.GetFiles(AppDir, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".xaml") || f.EndsWith(".cs"))
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                && !f.EndsWith($"{Path.DirectorySeparatorChar}App.xaml"))
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"(?<![\w])AccentButtonStyle\b"))
            .Select(Path.GetFileName);
        offenders.Should().BeEmpty();
    }

    private static double Luminance(string hex)
    {
        double C(int i)
        {
            var v = int.Parse(hex.AsSpan(1 + i * 2, 2), NumberStyles.HexNumber) / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * C(0) + 0.7152 * C(1) + 0.0722 * C(2);
    }

    private static double Contrast(string a, string b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void TextColorsMeetWcagAaOnEverySurface(string theme)
    {
        var colors = ThemeDictionaries()[theme].Elements().Where(e => e.Name.LocalName == "Color")
            .ToDictionary(e => (string)e.Attribute(X + "Key")!, e => e.Value.Trim());
        string[] surfaces = ["FPMicaBase", "FPMicaCard", "FPMicaPanel", "FPSurface"];
        string[] texts = ["FPTextPrimary", "FPTextSecondary", "FPTextTertiary", "FPAccentText"];
        foreach (var t in texts)
            foreach (var s in surfaces)
                Contrast(colors[t], colors[s]).Should().BeGreaterThanOrEqualTo(4.5, $"{t} on {s} ({theme})");
        foreach (var fill in new[] { "FPAccent", "FPAccentButtonHover", "FPAccentButtonPressed" })
            Contrast(colors["FPTextOnAccent"], colors[fill]).Should().BeGreaterThanOrEqualTo(4.5, $"text on {fill} ({theme})");
    }
}
