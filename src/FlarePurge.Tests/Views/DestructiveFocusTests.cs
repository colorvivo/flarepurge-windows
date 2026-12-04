using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Views;

/// <summary>
/// Destructive confirmations start with focus on Cancel, so Enter or Space
/// never purges or removes by accident (U-2). WinUI views can't be instantiated
/// in the test host, so this checks the source; the behaviour itself was checked
/// with UI Automation in the Windows VM (focus = CloseButton after Opened,
/// Enter closes without purging).
/// </summary>
public class DestructiveFocusTests
{
    private static readonly string AppDir = FindAppDir();

    private static string FindAppDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "FlarePurge.App", "Views")))
            dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("repo root"), "src", "FlarePurge.App");
    }

    private static string Source(string relative) => File.ReadAllText(Path.Combine(AppDir, relative));

    private static string Method(string source, string name)
    {
        var start = source.IndexOf(name + "(", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0, $"{name} exists");
        var next = Regex.Match(source[(start + name.Length)..], @"\n    (public|internal|private) ");
        return next.Success ? source.Substring(start, next.Index + name.Length) : source[start..];
    }

    [Fact]
    public void PurgeConfirmation_HasNoDefaultButtonAndFocusesCancel()
    {
        var body = Method(Source(Path.Combine("Views", "AppDialogs.cs")), "ShowPurgeConfirmAsync");
        body.Should().Contain("DefaultButton = ContentDialogButton.None");
        body.Should().Contain("FocusCloseButtonOnOpen(dialog)");
    }

    [Fact]
    public void ConfirmFlyout_FocusesCancel()
        => Source(Path.Combine("Views", "ConfirmFlyout.cs")).Should().Contain("cancel.Focus(FocusState.Programmatic)");

    [Fact]
    public void NoDialogMakesTheDestructiveButtonTheDefault()
    {
        var offenders = Directory.GetFiles(AppDir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => File.ReadAllText(f).Contains("ContentDialogButton.Primary", StringComparison.Ordinal))
            .Select(Path.GetFileName);
        offenders.Should().BeEmpty();
    }

    [Fact]
    public void EveryPurgeConfirmationGoesThroughTheSharedDialog()
    {
        // The tray, the zone list and the zone detail all confirm with
        // ShowPurgeConfirmAsync; none builds its own purge confirmation.
        foreach (var file in new[] { "TrayIconController.cs", Path.Combine("Views", "ZoneListView.xaml.cs"), Path.Combine("Views", "ZoneDetailView.xaml.cs") })
            Source(file).Should().Contain("ShowPurgeConfirmAsync", file);
    }
}
