# Armchro for Android

Armchro 0.4.0 is the first Android version. It is a **test release** that you install yourself (sideload). It
is not on Google Play.

The Android app uses the same core code as the Windows app (`src/Armchro.Core`): the address bar logic, the ad,
tracker and dangerous-site blocker, the themes (including the neon themes and see-through or invisible tabs),
history, bookmarks, settings and sessions. Android System WebView shows the web pages. That is Chromium, kept up
to date by Google Play, and it brings Chromium's sandbox and Google Safe Browsing.

## Install

1. Copy `Armchro-0.4.0-android.apk` to the phone, or download it there. The one APK works on 64-bit and
   32-bit ARM phones and on the x86_64 Android emulator.
2. Open the file. Android asks you to allow installing apps from that source (for example Files or your
   browser). Allow it for that app only. You can turn it off again afterwards.
3. Google Play Protect may say it doesn't know the app, because the app isn't on Google Play. Choose
   **More details → Install anyway** only if you got the APK from your own build or this conversation.
4. Open **Armchro**. To make it the default browser: Android Settings → Apps → Default apps → Browser app →
   Armchro.

Check the file before installing: its SHA-256 must match the `.sha256` file next to it, and the signing
certificate must match `signingCertSha256` in `Armchro-0.4.0-android.manifest.json`. Later versions signed with
the same key install over this one without losing data.

Requirements: Android 7.0 or newer.

## How well it is tested

0.4.0 was checked by hand on an Android 15 emulator, not on a real phone. It has no automated Android UI tests
yet. What was and was not checked: [TESTING.md](TESTING.md#android-040). Treat it as a test version, and report
anything that doesn't work.

## What works in 0.4.0 on Android

| Area | Android 0.4.0 |
|---|---|
| Browsing | Tabs in a scrollable strip (long-press a tab: close, close others, duplicate), address bar that opens addresses or searches, suggestions from history and bookmarks, back (also the system Back gesture), forward, reload/stop, find in page, desktop site, share, full-screen video, file uploads, pop-up blocker (pop-ups need a tap), links open in a new tab via long press |
| Start page | Search box and the most visited sites and bookmarks, in the theme's colours |
| Themes | All 12 themes, including Neon Night, Synthwave, Toxic Lime and Neon Sunset. **Tab look**: solid, see-through or invisible tab backgrounds (an accent underline marks the active tab) and a neon glow on the active tab. Changing a built-in theme creates your own copy, as on Windows. Themes made on Windows work too. |
| Privacy | Ad and tracker blocking with EasyList, EasyPrivacy and Armchro's built-in lists (updated every 4 days), hiding of empty ad boxes, per-site switch (shield in the address bar), optional blocking of third-party cookies |
| Security | Dangerous-site blocking (URLhaus and phishing lists) with a warning page, plus Android WebView's Safe Browsing; certificate errors are never bypassed; links to other apps (`tel:`, `mailto:`, `intent:`) need a tap and a confirmation; downloads of app installers (`.apk`) show a warning |
| Data | History, bookmarks, open tabs restored after a restart, clear browsing data (history, cookies and site data, cache) |
| Downloads | Through Android's download manager into the Downloads folder, with a notification |

Settings: menu **⋮ → Settings**.

## Not in the Android version yet

- Profiles and private tabs. All tabs share one set of cookies, because Android WebView has a single cookie
  store per app.
- Camera, microphone and location for sites. Requests are refused, and Armchro shows a short notice.
- Bookmark folders and editing, theme editor, custom filter rules editor, privacy dashboard, network monitor,
  performance manager, backup and restore (Windows only).
- Sec-GPC (Global Privacy Control) header: Android WebView cannot add headers to every request.
- Downloads from `blob:` and `data:` addresses, which some web apps use for generated files.
- Automatic updates: install a newer APK over the old one.

## How the blocker works on Android

Android WebView asks Armchro about every request before it is sent (`shouldInterceptRequest`), and blocked
requests get an empty response. Unlike WebView2 on Windows, WebView does not say what kind of resource a
request is. Armchro guesses it from the `Accept` header and the file extension. A request that could be a
script or a data fetch is checked against both kinds of rule. Rules limited to one resource type can therefore
apply a little differently than on Windows.

## Privacy

- Armchro's own network traffic is the same as on Windows: filter-list downloads (no cookies, no version or
  device information), and nothing else. There is no telemetry or crash reporting.
- History, bookmarks, settings, open tabs and filter lists stay in the app's private storage on the phone.
  Android cloud backup is turned off for Armchro (`allowBackup="false"`), so they are not copied to Google
  Drive.
- Uninstalling Armchro deletes all of its data.

## Building

See [BUILD.md](BUILD.md#android). In short: a .NET 10 SDK with the `android` workload, the Android SDK
(platform 36, build-tools 36) and JDK 17 or 21, then:

```powershell
powershell -ExecutionPolicy Bypass -File tools\build-android.ps1
```

It runs the unit tests, then builds and signs one APK with code for arm64-v8a, armeabi-v7a and x86_64. It
checks the signature, that the APK is not debuggable and that all three are inside, and writes
`dist\Armchro-0.4.0-android.apk` with its `.sha256` and manifest.
