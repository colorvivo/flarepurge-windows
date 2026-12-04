# Security Policy

FlarePurge handles Cloudflare API tokens, so we take security seriously. Thank you
for helping keep users safe.

## Supported versions

Security fixes are provided for the **latest released version** of FlarePurge for
Windows. Older versions are not patched — please update to the current release
available from [flarepurge.com](https://flarepurge.com).

## Reporting a vulnerability

**Please do not open a public issue for security vulnerabilities.**

Report privately through either channel:

- **GitHub Security Advisories** — go to the **Security** tab of this repository and
  choose **"Report a vulnerability"** (private vulnerability reporting). This is the
  preferred channel.
- **Website contact** — use the contact channel at
  [flarepurge.com](https://flarepurge.com) if you cannot use GitHub.

Please include: a description of the issue, steps to reproduce, the affected version
(Settings → About), your Windows version, and any relevant logs — **with all
Cloudflare API tokens redacted.**

We aim to acknowledge reports within a few business days and to coordinate a fix and
disclosure timeline with you.

## Scope

The most sensitive areas of the app, and the ones we care most about, are:

- **Token storage** — see "How your token is stored" below. Reports of tokens
  leaking to disk in plain text, logs, crash dumps, telemetry or the clipboard are
  high priority.
- **Certificate pinning** — the app pins the SPKI SHA-256 of the Google Trust
  Services intermediate and root certificates that issue `api.cloudflare.com` (and
  `flarepurge.com`, for the status file). Any certificate valid for those names and
  issued under those keys is accepted; anything else is refused, even if Windows
  trusts it. Reports of pin bypass or downgrade are in scope.
- **Network egress** — by design the app only contacts `api.cloudflare.com` and
  `flarepurge.com/status.json`. Any unexpected outbound connection is a valid report.
  The Microsoft Store build may include the optional, proprietary Pro module; it adds
  traffic only to `api.cloudflare.com/client/v4/graphql` (same host, same pinning) and to
  the Microsoft Store for the subscription itself.
- **Privilege / packaging** — MSIX manifest capabilities, `runFullTrust` usage.

## How your token is stored

Today the token is kept in the **Windows Credential Locker** (`PasswordVault`),
under the resource `com.colorvivo.flarepurge`. Be aware of what that does and does
not give you:

- It is encrypted at rest with DPAPI and tied to your Windows user account: other
  Windows users on the same PC cannot read it.
- It is **not isolated per app**. FlarePurge is a full-trust desktop app, so any
  program running under your Windows account can read entries in the Credential
  Locker, and they are visible in Control Panel → Credential Manager.
- Credential Locker entries **can roam** to other PCs signed in with the same
  Microsoft account, depending on your Windows sync settings.
- Entries are stored outside the app package, so uninstalling FlarePurge may not
  remove them. To remove the token, sign out of the account inside the app before
  uninstalling, or delete the `com.colorvivo.flarepurge` entries in Credential Manager.

A replacement store is being prepared: the token encrypted with DPAPI (current user)
plus app-private entropy, in the app's own package folder, which does not roam and is
deleted on uninstall, with automatic migration from the Credential Locker. This
section will be updated when it ships. On any desktop OS, malware running as your
user can read what you can read; a scoped token limits what it can do with it.

## Our security guarantees

- **No analytics, no tracking, no third-party telemetry SDKs.** Ever.
- API tokens are never written to disk in plain text and are never transmitted
  anywhere except Cloudflare's own API.
- The remote status file (`flarepurge.com/status.json`) can only pause the app. It
  cannot turn off certificate pinning, and the app never displays text from it.
- Use a **scoped Cloudflare API token** (`Zone:Read` + `Zone Cache Purge`) — never
  your Global API Key. FlarePurge never asks for it.

## A note on how fixes ship

FlarePurge is developed in a private core repository and mirrored here as the public,
MIT-licensed edition. Accepted security fixes are applied to the core and then
published to this repository as part of the next release. This lets us patch every
platform (Windows, macOS / iOS and Android) consistently.
