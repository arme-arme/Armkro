# Security policy

Armkro is a personal, hobby-scale browser built on Microsoft Edge WebView2 (Windows) and Android System WebView.
Web pages are rendered and sandboxed by those Chromium-based engines; Armkro adds the browser window, ad and
dangerous-site filtering, download checks and profiles around them. It is **not** audited, and it is not "fully
secure". Please read [docs/PRIVACY_AND_SECURITY.md](docs/PRIVACY_AND_SECURITY.md) before relying on it.

## Supported versions

Only the newest release of each platform gets security fixes.

| Platform | Supported |
|---|---|
| Windows | latest release only |
| Android | latest release only |

Bugs in the web engine itself (WebView2 / Chromium, Android System WebView) are fixed by Microsoft and Google: keep
the WebView2 Runtime and Android System WebView up to date (both update automatically by default).

## Reporting a vulnerability

Please **do not open a public issue** for a security problem. Use GitHub's private reporting instead:
**Security** tab of this repository → **Report a vulnerability**. Include the Armkro version (Settings → About),
Windows or Android version, steps to reproduce and what an attacker could gain.

You can expect an answer within about two weeks. This is a one-person project: fixes are made on a best-effort
basis, and the report is credited in the CHANGELOG unless you ask otherwise.

## What counts

In scope: anything that lets a web page or a downloaded file get around Armkro's own protections, for example
reading another profile's data, opening Armkro's internal pages or actions, switching off the dangerous-site or
download checks, storing passwords from addresses, or running code outside the web engine's sandbox.

Out of scope: bugs in Chromium / WebView2 / Android System WebView themselves (report those to Microsoft or Google),
filter lists that miss an ad, and attacks that need someone who already controls the user's Windows account.

## Releases and signing

- Windows packages are currently **not code-signed**; Windows SmartScreen will warn about them. Only download
  releases from this repository's Releases page, and compare its SHA-256 hash when one is published with the release.
  Code signing through the SignPath Foundation has been applied for and is not in place yet; who may sign what, once
  it is, is in the [code signing policy](docs/CODE_SIGNING.md).
- Automatic updates (Windows, from 0.5.0) are installed only if their description is signed with Armkro's update key and the
  downloaded program matches the SHA-256 in it; an older build is never installed. Whoever controls the developer's
  Windows account can sign updates. Programs that already run as you can change Armkro.exe directly; the update check
  does not protect against those.
- The Android APK is signed with the project's own release key. An APK signed with any other key is not an
  official build; Android refuses to install it over an official one.
