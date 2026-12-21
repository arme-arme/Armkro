# Armkro Browser

Armkro was called **Armchro** until version 0.6.0 (December 2026). Website: https://armkro.pages.dev

A customizable Windows web browser built with C#, WPF and Microsoft Edge WebView2 (Chromium).
Armkro does not have its own rendering engine: web pages are displayed by the same Chromium engine
used by Microsoft Edge, so sites behave as they do in Chrome and Edge, with Chromium's sandbox, site
isolation and certificate checks fully enabled.

Version **0.4.0** is the first **Android** version: a test release you install yourself, with the same ad
blocker, the neon themes and see-through or invisible tabs. See [docs/ANDROID.md](docs/ANDROID.md). On Windows,
**0.3.0** (security and reliability release) is still the current release. See [CHANGELOG.md](CHANGELOG.md) and
the test report [docs/SECURITY_TESTING_0.3.0.md](docs/SECURITY_TESTING_0.3.0.md). The Windows source code already
contains the 0.4.0 performance work (a faster ad blocker, a compiled filter cache, less memory in Armkro's own
process; measured in [docs/PERFORMANCE_0.4.0.md](docs/PERFORMANCE_0.4.0.md)) and the 0.4.1 work in progress (the
first start is as fast as a normal one again, plus security fixes; measured in
[docs/PERFORMANCE_0.4.1.md](docs/PERFORMANCE_0.4.1.md)). 0.4.1 has been built and tested on the developer's PC
(unsigned) but not released, and not yet tested in Windows Sandbox.

## Features

| Area | What works in 0.3.0 |
|---|---|
| Browsing | Tabs (top or vertical, with a list that shrinks to icons), tab groups (0.5.0), address bar with Google search by default, local history and bookmark suggestions, back/forward (with history menus), reload / hard reload, home, find on page, zoom, print, save page, full screen, developer tools, context menus, pop-up blocker, keyboard shortcuts |
| Sessions | Session restore, crash recovery (tabs saved every few seconds), recently closed tabs, private windows |
| Profiles | Independent profiles (for example Personal, School, Work), each with its own cookies, sign-ins (separate Google accounts), history, bookmarks, settings and site data; name and picture of your choice; create, edit, delete, quick switch, "Who's using Armkro?" picker at startup |
| Bookmarks and history | Bookmarks bar, star button, bookmark manager with folders, HTML import/export (Chrome, Edge, Firefox format), searchable history, clear browsing data by time range |
| Downloads | Download manager with pause/resume/cancel, risky-file warnings, Microsoft Defender scan of finished files, Mark of the Web |
| Customization | 8 theme presets, custom theme editor, theme import/export, fonts, corner style, density, tab position, sidebar, toolbar buttons, new tab page layout and background; changes apply instantly without restarting |
| Privacy | Built-in ad and tracker blocking (EasyList, EasyPrivacy and other Adblock Plus / hosts lists), custom rules, one-click on/off per site, element hiding, dangerous-site blocking, WebView2 tracking prevention levels, Global Privacy Control, cookie manager, privacy dashboard |
| Security | Security center: SmartScreen status, download scanning, dangerous-site lists, HTTPS and certificate details, security event history, site permissions (camera, microphone, location, notifications, clipboard and more) |
| Performance | Sleeping tabs, automatic and manual unloading, unloading under memory pressure, lower memory priority for background tabs, minimized windows stop rendering, one shared engine for all profiles, performance manager with measured per-process memory and CPU (including Armkro's own process), hardware acceleration switches, start with Windows |
| Network | Optional network monitor (only active while open): URLs, methods, status codes, timing, sizes, remote addresses, blocked requests, filtering, CSV export |

What is not in 0.3.0 is listed honestly in [docs/ROADMAP.md](docs/ROADMAP.md).

## Quick start

1. Download `Armchro-0.3.0-win-x64.zip` from the release and unzip it.
2. Right-click `install.ps1` and choose **Run with PowerShell** (or run
   `powershell -ExecutionPolicy Bypass -File install.ps1`). No administrator rights are needed.
3. Start **Armkro** from the Start menu.

**Android:** install `Armchro-0.4.0-android.apk` on the phone (allow installing from that source when
Android asks). Details and what the Android version can't do yet: [docs/ANDROID.md](docs/ANDROID.md).

You can also run `Armkro.exe` directly without installing. Requirements: Windows 10 (1809 or later) or
Windows 11 x64 and the Microsoft Edge WebView2 Runtime (already present on Windows 11 and on Windows 10
with Edge). Details: [docs/INSTALL.md](docs/INSTALL.md).

## Before you use it

- Armkro is a one-person project and has **not** had an independent security audit. Web pages run in the same
  Chromium sandbox as in Microsoft Edge (Windows) or in Android System WebView, but Armkro's own code (filtering,
  downloads, profiles, internal pages) is only as safe as its tests show. What was and was not tested is listed in
  [docs/SECURITY_TESTING_0.3.0.md](docs/SECURITY_TESTING_0.3.0.md) and [docs/ROADMAP.md](docs/ROADMAP.md).
- The Windows package is **not code-signed**, so Windows SmartScreen warns when you first run it. Download it only
  from this repository's Releases page.
- The Android APK is a sideload test release, signed with the project's own key.
- Found a security problem? Please report it privately: see [SECURITY.md](SECURITY.md).

## Code signing policy

Free code signing for the Windows program and installer is being applied for at the SignPath Foundation and is
**not in place yet**: current releases are unsigned. Once it is approved, signed releases will say "Free code signing
provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org)".
Only builds made by this repository's GitHub Actions workflow from `main` and approved by hand are signed. Team and
roles (committer, reviewer and approver: [arme-arme](https://github.com/arme-arme)), what is and is not signed, and
the privacy statement: [docs/CODE_SIGNING.md](docs/CODE_SIGNING.md).

## Building from source

```powershell
dotnet test tests/Armkro.Tests                                     # 258 unit tests
dotnet build src/Armkro.App -p:ArmkroTestHooks=true -o tests\.e2e-app; dotnet test tests/Armkro.E2E   # end-to-end
dotnet run --project src/Armkro.App
powershell -ExecutionPolicy Bypass -File tools/build-release.ps1   # tests + single-file exe + zip
```

Requires the .NET 10 SDK. The Android app also needs the .NET `android` workload, the Android SDK and a JDK:
`tools/build-android.ps1`. See [docs/BUILD.md](docs/BUILD.md).

## Documentation

- [Armkro for Android](docs/ANDROID.md)
- [User guide and keyboard shortcuts](docs/USER_GUIDE.md)
- [Installation](docs/INSTALL.md)
- [Building](docs/BUILD.md)
- [Architecture](docs/ARCHITECTURE.md)
- [Privacy and security](docs/PRIVACY_AND_SECURITY.md)
- [Code signing policy](docs/CODE_SIGNING.md) (being applied for, not in place yet)
- [Testing (unit and end-to-end) and the Chrome comparison](docs/TESTING.md)
- [Security and reliability test report 0.3.0](docs/SECURITY_TESTING_0.3.0.md)
- [Release-readiness report 0.3.0](docs/RELEASE_READINESS_0.3.0.md) (tested and untested areas, open issues, build identifier)
- [Performance investigation and measurements](docs/PERFORMANCE.md) (0.2.0)
- [Performance work for 0.4.0](docs/PERFORMANCE_0.4.0.md) (0.3.0 versus 0.4.0 under identical conditions; Windows 0.4.0 not yet released)
- [Performance work for 0.4.1](docs/PERFORMANCE_0.4.1.md) (0.4.0 versus 0.4.1, three rounds; the first-start regression is gone)
- [Roadmap and known limitations](docs/ROADMAP.md)
- [Version history](CHANGELOG.md)

## Repository layout

```
src/Armkro.Core     Engine-independent services: settings, profiles, SQLite data, filter engine,
                     security helpers, themes, sessions (fully unit tested)
src/Armkro.App      WPF application: windows, tabs, WebView2 integration, internal pages
src/Armkro.Android  Android app (.NET for Android, Android System WebView); built with tools/build-android.ps1
tests/Armkro.Tests  xUnit tests for the core library
tools/               Release build, installer, uninstaller, benchmark, startup and process-report scripts
docs/                Documentation
```

## License

Armkro is free software under the [GNU General Public License v3.0](LICENSE): you may use, study, change and share
it, and versions you share must stay under the same license with their source code. The components it uses keep
their own licenses: see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
