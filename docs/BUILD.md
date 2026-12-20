# Building Armchro

## Prerequisites

- Windows 10/11 x64
- .NET 10 SDK (`winget install Microsoft.DotNet.SDK.10`)
- Microsoft Edge WebView2 Runtime (present on Windows 11 and with Edge on Windows 10)
- Optional: Visual Studio 2026 or VS Code with the C# Dev Kit

NuGet packages (restored automatically): `Microsoft.Web.WebView2`, `Microsoft.Data.Sqlite`, and xUnit for tests.

## Commands

```powershell
# Restore, build everything
dotnet build Armchro.slnx

# Unit tests (filter engine, address bar, data layer, security helpers, themes, settings)
dotnet test tests/Armchro.Tests

# Run the browser from source (Debug)
dotnet run --project src/Armchro.App

# Run against a throwaway data folder (does not touch your real profiles)
$env:ARMCHRO_DATA_DIR = "$env:TEMP\armchro-dev"; dotnet run --project src/Armchro.App

# Release package: tests + self-contained single-file exe + zip in dist\
powershell -ExecutionPolicy Bypass -File tools/build-release.ps1
```

## Android

`src/Armchro.Android` is not part of `Armchro.slnx`, so the Windows solution keeps building with a plain .NET
SDK. Building it needs:

- a .NET 10 SDK with the `android` workload (`dotnet workload install android`). The script defaults to a private
  copy in `%LOCALAPPDATA%\Armchro-dev\dotnet10` (an unzipped .NET SDK, which installs workloads without
  administrator rights); pass `-Dotnet` to use another one;
- the Android SDK with platform 36 and build-tools 36 (Android Studio installs it in `%LOCALAPPDATA%\Android\Sdk`);
- JDK 17 or 21 (found automatically in `C:\Program Files\Java` or Android Studio's `jbr`);
- the signing key `armchro-release.keystore`, `keystore-password.txt` and `key-password.txt` in
  `%USERPROFILE%\.armchro-signing`. Keep
  a backup of this folder: updates must be signed with the same key, or Android refuses to install them over
  the old version. Never commit it (`.gitignore` excludes `*.keystore` and the password file).

```powershell
powershell -ExecutionPolicy Bypass -File tools\build-android.ps1   # unit tests + signed APK in dist\
```

The output is one APK for 64-bit ARM, 32-bit ARM and x86_64: `dist\Armchro-<version>-android.apk`, its
`.sha256` and `Armchro-<version>-android.manifest.json` (build identifier, package name, versionCode, signing
certificate). The script passes `-p:RuntimeIdentifier=android-arm64` only to get past a .NET 10 restore problem:
a trimmed build without any RuntimeIdentifier makes restore look for a Windows Mono runtime pack that does not
exist. The Android SDK still builds every ABI in the project's `RuntimeIdentifiers`, and the script checks that.
Debug builds (`dotnet build src/Armchro.Android`) only run when they are deployed by Visual Studio or with
`dotnet build -t:Install`. A plain `adb install` of a Debug APK closes immediately, because the code is
deployed separately ("fast deployment").

`tools/build-release.ps1` produces:

- `publish\Armchro.exe` - self-contained, single file (no .NET needed on the target PC). It is
  ReadyToRun-compiled and deliberately not compressed (~147 MB): in measurements this started ~0.4 s
  faster and used ~70 MB less memory than the compressed variant; the zip is compressed anyway.
- `dist\Armchro-<version>-win-x64.zip` - exe, installer, uninstaller, README, user guide, changelog
- `dist\Armchro-<version>-win-x64.zip.sha256` - checksum

## Versioning

The version lives in `Directory.Build.props` (`<Version>`). Update it and `CHANGELOG.md` before a release.

## Project layout

| Project | Target | Purpose |
|---|---|---|
| `src/Armchro.Core` | `net10.0-windows` class library | Settings, profiles, SQLite repositories, filter engine, security helpers, themes, sessions. No UI or WebView2 dependency, fully unit tested. |
| `src/Armchro.App` | `net10.0-windows` WPF exe | Windows, tabs, WebView2 integration, internal web pages (embedded resources). |
| `tests/Armchro.Tests` | xUnit | Tests for `Armchro.Core`. |

## Debugging tips

- Logs: `%LOCALAPPDATA%\Armchro\Logs\armchro-YYYYMMDD.log` (Settings → About → Open log folder).
- Developer tools for any page: F12. Engine task manager: menu → Engine task manager.
- Startup: the log contains `Startup: <phase> at +<ms> ms` lines from process start to the first loaded page.
- `ARMCHRO_UI_RENDER=software|hardware` overrides the interface rendering setting for one run.
- Internal pages (new tab page, warning page) live in `src/Armchro.App/Assets/web` and are embedded into
  the exe; they are copied into each profile's `Web` folder at startup and served from the private host
  `https://app.armchro.internal/`.

## Performance tools

| Script | Purpose |
|---|---|
| `tools/process-report.ps1 [-DataDir <dir>] [-SampleSeconds 5] [-Detail]` | Memory (private, working set) and CPU of every process of a running Armchro instance, grouped by role. |
| `tools/startup-time.ps1 [-Runs 3] [-DataDir <dir>]` | Warm starts of `publish\Armchro.exe` with a test profile, time until the window exists. |
| `tools/benchmark.ps1 [-Browsers Armchro,Chrome] [-Urls ...]` | Armchro vs Chrome / Edge with fresh profiles on the same pages; results in `benchmarks\`. |

Close Armchro before running `startup-time.ps1` or `benchmark.ps1`. Method and results:
[PERFORMANCE.md](PERFORMANCE.md).

## Automatic updates (Windows)

Armchro installs a build by itself only if its description is signed with the update key:

1. `tools\build-release.ps1` stamps the UTC build time into the program, writes `dist\armchro-win-x64.update.json` (build
   number, sizes and SHA-256 of the zip and of Armchro.exe) and signs it (`.sig`) with `tools\sign-update.ps1`. Use
   `-PublishDir <folder>` to leave the copy in `publish\`, which the developer's own shortcut opens, alone.
2. Publish a (private) GitHub release with the zip, `armchro-win-x64.update.json` and `armchro-win-x64.update.json.sig`.
   Drafts and pre-releases are ignored.

The key is a Windows key of the developer's account, created as not exportable (`tools\sign-update.ps1 -CreateKey`). It
cannot be backed up: on a new PC create a new one, put its public half into `UpdateKeys` and install that build once by
hand. It is separate from the Android key and is not a code-signing certificate.
