# FlarePurge for Windows

**FlarePurge** is a focused, native Windows app for purging Cloudflare cache — nothing more, nothing less. One job, done well: clear your cache in a click, without opening a browser or the Cloudflare dashboard.

No analytics, no tracking, no third-party SDKs. The only outbound requests go to `api.cloudflare.com` and to `flarepurge.com/status.json` (a remote kill switch that can only pause the app). Your API tokens live in the Windows Credential Locker, never in a config file — see [SECURITY.md](SECURITY.md) for exactly what that protects against.

> **Get FlarePurge from the [Microsoft Store](https://apps.microsoft.com/detail/9P085X47J8N0)**
> (also linked from [flarepurge.com](https://flarepurge.com)). You don't need to compile
> anything to use it. There are no signed sideload builds or GitHub releases at the moment;
> the Store is the only official binary.
>
> **Apple (macOS & iOS) and Android are open source too**, under the same MIT license, in
> [colorvivo/flarepurge-apple](https://github.com/colorvivo/flarepurge-apple) and
> [colorvivo/flarepurge-android](https://github.com/colorvivo/flarepurge-android).

## Screenshots

|  |  |
|---|---|
| ![Zone list](docs/screenshots/01-zone-list.png) | ![Selective purge](docs/screenshots/02-selective-purge.png) |
| ![Purge confirmation](docs/screenshots/03-purge-confirm.png) | ![Settings](docs/screenshots/04-settings.png) |

## Features

- **Purge everything** — clear a zone's entire cache in one click.
- **Selective purge** — by URL (batched automatically) or by host.
- **Multi-account** — add several API tokens, switch between them, automatic grouping when a token spans multiple Cloudflare accounts.
- **Favorites** — star zones and bulk-purge them ("Purge N favorite zones" / "Purge all zones in account X").
- **Session history** — timestamp, result and purge ID for each operation.
- **System tray companion** — quick-purge from the tray without opening the main window; minimize-to-tray on close (optional).
- **Keyboard shortcuts** — reload, search, settings, jump-to-favorite, quick purge.
- **21 languages**, live theme switching (Auto / Light / Dark), optional confirm-before-purge.
- **Accessibility baseline** — AutomationProperties, contrast, touch targets.

## Security

- API tokens stored in the **Windows Credential Locker** (`PasswordVault`, backed by DPAPI) — never on disk in plain text.
- **Certificate pinning** (SPKI SHA-256) against `api.cloudflare.com`.
- Use a scoped **Cloudflare API token** with only *Cache Purge* permissions — never your Global API Key.

## Stack

- **WinUI 3** + **Windows App SDK**, **C# 13**, **.NET 10**.
- Targets **Windows 10 21H2 (build 19041)** and above; Fluent Design (Mica on Windows 11, Acrylic fallback on Windows 10).
- **HttpClient** with certificate pinning; **CommunityToolkit.Mvvm** (`ObservableObject` + `RelayCommand`); `Microsoft.Extensions.DependencyInjection`.
- **xUnit** + **FluentAssertions** for tests.

## Project layout

```
flarepurge-windows/
├── FlarePurge.sln
├── global.json                  # .NET SDK pin
├── Directory.Build.props        # Shared config (versioning, C# 13, nullable)
├── .editorconfig                # C# naming + formatting rules
├── .github/workflows/build.yml  # CI on windows-latest (build + test + MSIX)
└── src/
    ├── FlarePurge.Core/         # Domain + Cloudflare API client (+ Edition/ interface)
    ├── FlarePurge.EditionStub/  # Free edition module: no features, nothing to buy
    ├── FlarePurge.App/          # WinUI 3 app (Themes, Strings, Assets, views)
    └── FlarePurge.Tests/        # xUnit + FluentAssertions
```

## Build

Requires **Windows 10/11** with the **.NET 10 SDK** and **Visual Studio 2022** (Windows App SDK / WinUI workload) for the app project.

```powershell
git clone https://github.com/colorvivo/flarepurge-windows.git
cd flarepurge-windows

# Core (portable .NET) + tests
dotnet restore
dotnet build src/FlarePurge.Core/FlarePurge.Core.csproj
dotnet test  src/FlarePurge.Tests/FlarePurge.Tests.csproj

# App (WinUI 3 — requires msbuild)
msbuild src/FlarePurge.App/FlarePurge.App.csproj `
  /p:Configuration=Debug /p:Platform=x64 /restore
```

CI builds and tests on every push and produces a sideloadable MSIX artifact — see [`.github/workflows/build.yml`](.github/workflows/build.yml).

## FlarePurge Pro

This repository is the **free edition** of FlarePurge, and it is complete: multi-account,
full and selective purge (URL and host), bulk purge, favorites and history all live here,
under the MIT license, with no limits and no nagging.

The builds on the App Store, Google Play and the Microsoft Store also offer
**FlarePurge Pro**, an optional subscription with a free trial that adds read-only extras
such as purge by cache tag and prefix, purge templates, scheduled purges, cache analytics,
notifications, widgets and shortcuts, and CSV export. Pro uses the same API token with a
few extra *read* permissions; it never asks for write access beyond Cache Purge.

Pro is developed in a separate, proprietary module that is **not** part of this repository.
Here it is replaced by a small stub, so this code builds the free app exactly as published,
with no purchase code, no store SDKs and no Pro features. Pro follows the same rules as the
rest of the app: no analytics, no tracking, and network traffic only to `api.cloudflare.com`
(same certificate pinning) and to the platform's own store for the subscription.

Contributions to this repository are accepted under the MIT license and may also ship in
the store builds. "FlarePurge" and its logo are not covered by the MIT license: forks must
use a different name and icon.

## Contributing

Contributions are welcome — see [CONTRIBUTING.md](CONTRIBUTING.md). FlarePurge stays deliberately narrow: **it only purges cache.** DNS, WAF, analytics and other Cloudflare features are out of scope by design.

## More from Color Vivo

FlarePurge is built by [Color Vivo Internet, SL](https://www.colorvivo.com). We make a small family of privacy-first tools — several of them open source. Try them, use them, and contribute to the open ones:

| Project | What it is |
|---------|------------|
| **[iSkitch](https://iskitch.com)** | Capture, annotate and share screenshots on macOS in one click. *(Mac App Store)* |
| **[ImageForge](https://imageforge.info)** | Lossless image compression on macOS, 100% on-device — nothing uploaded. *(free + Pro)* |
| **[MboxShell](https://github.com/dcarrero/mboxshell)** | Fast Rust terminal viewer for huge MBOX files (Gmail Takeout, 50 GB+) without loading them into memory. *(open source)* |
| **[Mbox Viewer](https://mboxviewer.net)** | Open, read and search MBOX & EML files of any size on Mac & Windows, fully offline. *(free up to 500 MB)* |
| **[Online Mbox Viewer](https://onlinemboxviewer.com)** | Read MBOX & EML archives right in your browser — nothing is uploaded. *(open source, free)* |
| **[DocProtect](https://docprotect.net)** | Watermark and redact sensitive documents before sharing; all processing on-device. *(free for personal use)* |
| **[files.co](https://files.co)** | 20 PDF tools that run entirely in your browser — edit PDFs, upload nothing. *(free)* |
| **[reader.me](https://reader.me)** | Free in-browser PDF toolkit — merge, split, convert, OCR and sign, all on your device. *(free)* |
| **[LocalKeep](https://localkeep.net)** | On-device AI to summarize, extract and rewrite text with zero network requests. *(free)* |
| **[DNSgratis](https://dnsgratis.com)** | A free guide to the best public DNS servers, with setup guides and comparisons. *(free)* |

## License

Released under the [MIT License](LICENSE). Copyright © 2026 Color Vivo Internet, SL.

Cloudflare is a trademark of Cloudflare, Inc. FlarePurge is an independent project and is not affiliated with or endorsed by Cloudflare, Inc.
