using System;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using FlarePurge.App.Localization;

namespace FlarePurge.App.ViewModels;

public sealed partial class AboutViewModel : ObservableObject
{
    private readonly FlarePurge.Core.Edition.IEdition _edition;

    public AboutViewModel(FlarePurge.Core.Edition.IEdition edition) => _edition = edition;

    public string AppName => "FlarePurge";

    // U-13: localized (this was a fixed English line in every language).
    public string Tagline => L.S("prefs_about_tagline");

    public string Version
    {
        get
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version;
            return version is null ? "1.8.0" : $"{version.Major}.{version.Minor}.{version.Build}";
        }
    }

    public string Copyright => $"© {DateTime.Now.Year} Color Vivo Internet, SL";

    public string Website => "https://flarepurge.com";

    public string SupportEmail => "support@flarepurge.com";

    public string PrivacyUrl => "https://flarepurge.com/privacy";

    public string RepositoryUrl => "https://github.com/colorvivo/flarepurge-windows";

    // Info-table rows (paridad Mac v1.7.x — §8 About). Values are locale-neutral
    // technical labels ("Cloudflare v4 API", "DPAPI") except for Tracking and Price
    // which pull from Apple keys.
    public string BuiltWith => "C# 13 · WinUI 3";
    public string Backend => "Cloudflare v4 API";
    public string Tracking => L.S("mac_about_spec_tracking_value");
    public string TokenStorage => "Windows Credential Vault · DPAPI";
    public string Languages => L.S("mac_about_spec_languages_value");
    // The edition may replace the price line; the free edition keeps this text.
    public string Price => _edition.AboutPriceLabel() ?? L.S("mac_about_spec_price_value");

    public string MadeWith => L.S("mac_about_madeWith");

    public string CloudflareDisclaimer => L.S("mac_about_disclaimer");
}
