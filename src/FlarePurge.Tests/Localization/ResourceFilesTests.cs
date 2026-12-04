using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Localization;

/// <summary>
/// Static checks over the App's 21 Resources.resw files and its XAML (they live in
/// the App project, which the test host can't load, so they are read from disk).
/// </summary>
public class ResourceFilesTests
{
    private static readonly string RepoRoot = FindRepoRoot();
    private static readonly string StringsDir = Path.Combine(RepoRoot, "src", "FlarePurge.App", "Strings");

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "FlarePurge.App", "Strings")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("repo root with src/FlarePurge.App/Strings");
    }

    private static Dictionary<string, string> Load(string locale)
        => XDocument.Load(Path.Combine(StringsDir, locale, "Resources.resw"))
            .Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? string.Empty);

    public static IEnumerable<object[]> Locales()
        => Directory.GetDirectories(StringsDir).Select(d => new object[] { Path.GetFileName(d) });

    [Fact]
    public void ThereAre21Locales() => Locales().Should().HaveCount(21);

    // Values migrated from Apple's xcstrings kept printf placeholders ("%lld"),
    // which string.Format prints literally ("Purgar %lld favoritas").
    [Theory]
    [MemberData(nameof(Locales))]
    public void NoPrintfPlaceholders(string locale)
    {
        var bad = Load(locale).Where(kv => Regex.IsMatch(kv.Value, @"%(\d\$)?(l{0,2}d|@|s)")).Select(kv => kv.Key);
        bad.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Locales))]
    public void SameKeysAsEnglish(string locale)
    {
        var en = Load("en").Keys.ToHashSet();
        var keys = Load(locale).Keys.ToHashSet();
        en.Except(keys).Should().BeEmpty("every key must be translated in {0}", locale);
        keys.Except(en).Should().BeEmpty();
    }

    // A translation may not use a {n} index English doesn't pass (string.Format
    // would throw FormatException at runtime).
    [Theory]
    [MemberData(nameof(Locales))]
    public void PlaceholdersMatchEnglish(string locale)
    {
        static int MaxIndex(string v) => Regex.Matches(v, @"\{(\d+)\}").Select(m => int.Parse(m.Groups[1].Value)).DefaultIfEmpty(-1).Max();
        var en = Load("en");
        var bad = Load(locale)
            .Where(kv => en.TryGetValue(kv.Key, out var e) && MaxIndex(kv.Value) > MaxIndex(e))
            .Select(kv => kv.Key);
        bad.Should().BeEmpty();
    }

    // QA 1.8 (Dec 2026): 78 strings shipped in English in 13 languages. A value equal to
    // English is a fallback unless it is listed here: brand names, placeholders-only
    // formats and words that are spelt the same in that language ("OK", "Status",
    // "Token"...). "*" = every language. Add an entry only after checking the word
    // really is the right one in that language.
    private static readonly Dictionary<string, string> SameAsEnglishAllowed = new()
    {
        ["a11y_zoneRow"] = "nb nl pl sv",
        ["about_build"] = "ca de es es-MX fr hu it nb nl pl pt-PT ro sv",
        ["about_githubMenu"] = "*",
        ["about_spec_backend"] = "ca de el es es-MX fr hu it nb nl pl pt-PT ro sv",
        ["about_spec_tracking"] = "de nl",
        ["about_supportMenu"] = "de fr sv",
        ["about_version"] = "de fr sv",
        ["about_webMenu"] = "de nl",
        ["accounts_defaultLabel"] = "es es-MX",
        ["action_ok"] = "de el es es-MX fr hu it ja nb nl pl pt-PT ro sv",
        ["app_name"] = "*",
        ["bulk_summaryErrorsHeader"] = "ca",
        ["duration_hoursMinutesFmt"] = "ca es es-MX fr it pt-PT ro sv",
        ["duration_minutesFmt"] = "ca es es-MX fr it nb nl pl pt-PT ro sv",
        ["history_entryBulkAccountFmt"] = "nl",
        ["history_entryHostOneFmt"] = "el es es-MX hu it nl pl",
        ["history_entryHostsFmt"] = "el es es-MX nl",
        ["history_entryUrlOneFmt"] = "ca de el es es-MX fr hu it nb nl pl pt-PT ro sv th",
        ["history_entryUrlsFmt"] = "ca de el es es-MX nl pt-PT",
        ["ios_recent_hosts"] = "ca el es es-MX nl pt-PT",
        ["ios_recent_urls"] = "ca de el es es-MX fr pt-PT",
        ["ios_zones_count_unit"] = "ca fr nl th",
        ["mac_about_spec_backend"] = "ca de el es es-MX fr hu it nb nl pl pt-PT ro sv",
        ["mac_about_spec_tracking"] = "ca de es es-MX fr it nl pt-PT",
        ["mac_onboarding_trust_keychain"] = "ro",
        ["mac_settings_feedback"] = "de es es-MX it nl pl pt-PT ro",
        ["mac_zoneTable_filter_account"] = "it nl",
        ["mac_zone_meta_account"] = "it nl",
        ["mac_zone_meta_status"] = "de nb nl sv",
        ["mac_zone_meta_type"] = "es es-MX fr nb pl ro sv",
        ["prefs_about_website"] = "de nl",
        ["prefs_general"] = "ca es es-MX ro",
        ["prefs_privacy_legal"] = "ca es es-MX pt-PT",
        ["selective_tagHosts"] = "ca de el es es-MX fr it nl pt-PT",
        ["selective_tagUrls"] = "ca de es es-MX fr pt-PT",
        ["selective_type"] = "fr nb nl",
        ["selective_urlCounterFmt"] = "*",
        ["settings_section_privacy"] = "it nl",
        ["sidebar_zones"] = "ca fr nl",
        ["tokenWizard_tokenHeader"] = "ca de el es es-MX hu it nb nl pl pt-PT ro sv",
        ["tray_accountsHeader"] = "nl",
        ["tray_balloonPurgeIdFmt"] = "ca de el es es-MX it ja ko nb nl pl pt-PT ro sv th",
        ["zoneDetail_overline_account"] = "it nl",
        ["zoneDetail_overline_nameservers"] = "ca es es-MX pt-PT",
        ["zoneDetail_overline_plan"] = "de es es-MX fr nb nl pl ro sv",
        ["zoneList_overline"] = "ca fr nl",
        ["zoneList_title"] = "ca fr nl",
        ["zoneTable_account"] = "it nl",
        ["zoneTable_name"] = "de",
        ["zoneTable_status"] = "de nb nl pl sv",
    };

    [Theory]
    [MemberData(nameof(Locales))]
    public void EveryStringIsTranslated(string locale)
    {
        if (locale == "en") return;
        var en = Load("en");
        var untranslated = Load(locale)
            .Where(kv => en.TryGetValue(kv.Key, out var e) && kv.Value == e)
            .Where(kv => !(SameAsEnglishAllowed.TryGetValue(kv.Key, out var ls)
                           && (ls == "*" || ls.Split(' ').Contains(locale))))
            .Select(kv => $"{kv.Key} = \"{kv.Value}\"");
        untranslated.Should().BeEmpty("{0} must not fall back to English", locale);
    }

    // David, 2 Dec 2026: Spanish says «favoritos», Catalan «preferits», as on Apple and Android.
    [Theory]
    [InlineData("es")]
    [InlineData("es-MX")]
    public void SpanishUsesFavoritos(string locale)
        => Load(locale).Where(kv => Regex.IsMatch(kv.Value, @"\bfavoritas?\b", RegexOptions.IgnoreCase))
            .Select(kv => kv.Key).Should().BeEmpty();

    [Fact]
    public void CatalanUsesPreferits()
        => Load("ca").Where(kv => Regex.IsMatch(kv.Value, @"\b(favorit|favorits|favorita|favorites|preferides?|preferida)\b", RegexOptions.IgnoreCase))
            .Select(kv => kv.Key).Should().BeEmpty();

    // David, 2 Dec 2026: the tray purges the favourites of ALL accounts and must say
    // so in every language (the list only purges the active account's).
    private static readonly string[] AllAccountsKeys =
        ["tray_purgeFavsAllAccountsFmt", "bulk_confirmFavsAllAccountsFmt", "bulk_confirmFavsAllAccountsBody"];

    [Theory]
    [MemberData(nameof(Locales))]
    public void TrayAllAccountsTextIsTranslated(string locale)
    {
        if (locale == "en") return;
        var en = Load("en");
        var values = Load(locale);
        AllAccountsKeys.Where(k => values[k] == en[k]).Should().BeEmpty("{0} must not fall back to English", locale);
    }

    [Theory]
    [InlineData("es", "de todas las cuentas")]
    [InlineData("es-MX", "de todas las cuentas")]
    [InlineData("ca", "de tots els comptes")]
    [InlineData("en", "from all accounts")]
    public void TrayAllAccountsTextNamesAllAccounts(string locale, string phrase)
    {
        var values = Load(locale);
        values["tray_purgeFavsAllAccountsFmt"].Should().Contain(phrase);
        values["bulk_confirmFavsAllAccountsFmt"].Should().Contain(phrase);
    }

    // U-13: user-visible text in XAML must come from the .resw files.
    [Fact]
    public void XamlHasNoHardcodedText()
    {
        var appDir = Path.Combine(RepoRoot, "src", "FlarePurge.App");
        var offenders = new List<string>();
        foreach (var file in Directory.GetFiles(appDir, "*.xaml", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text, @"\b(Text|Content|Header|PlaceholderText|ToolTipService\.ToolTip|AutomationProperties\.Name)=""([^""{]*\p{L}[^""]*)"""))
            {
                var value = m.Groups[2].Value;
                if (value is "flarepurge.com" or "FlarePurge") continue; // brand / domain
                offenders.Add($"{Path.GetFileName(file)}: {m.Value}");
            }
        }
        offenders.Should().BeEmpty();
    }
}
