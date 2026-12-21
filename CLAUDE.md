# Armkro: guide for Claude

Armkro is the user's own browser: a Windows app (C#, .NET 10, WPF, Microsoft Edge WebView2, SQLite) and, since 0.4.0,
an Android app (.NET 10 for Android, Android System WebView), sharing `Armkro.Core`. Started 2026-12-02. This file
replaces the notes of the earlier chat sessions; read it before working.

## Rules the user set (always apply)

- **arme-arme/Armkro is public** since the user's launch decision on 2026-12-21 (release v0.6.1). Every release there
  is public at once: check releases, docs and commits for personal data (e-mail addresses, paths, device details)
  before pushing, and ask the user before changing anything public that users see (releases, website claims). The
  other repositories (Armkro-browser, Armchro archive, armkro-website) stay **private**; never make them public.
- **Commit or push only when the user asks.**
- **Never print, copy, move or commit the Android signing key or its passwords** (`%USERPROFILE%\.armchro-signing`,
  ACL: current user only). Losing it means updates can no longer install over 0.4.0 on phones. The same goes for the
  Windows update key and, once code signing exists, the SignPath API token (a GitHub secret only).
- Never say Windows builds are code-signed until a signed release exists (SignPath Foundation: being applied for
  2026-12-21, not approved yet; see `docs/CODE_SIGNING.md`). Only the user submits applications and approves signing
  requests.
- Never weaken security, filtering, profile isolation, download protection (SmartScreen, Defender) or data
  preservation, not even to improve a benchmark.
- **Measure, don't assume:** every optimization needs measured before/after numbers; ideas that do not help are
  documented as "measured and rejected" (see the performance reports).
- Docs must be honest: say what was tested and what was not; never call Armkro "fully secure"; clearly mark
  unsigned builds; do not claim clean-system compatibility without a Windows Sandbox run.
- Never approve UAC, permission or install prompts for the user. Every download needs the user's explicit OK
  (say file name, source and size). The Windows Sandbox downloading the WebView2 Runtime inside itself was approved for
  the 0.4.1 sandbox benchmark.
- Never run `tools\sandbox\clean-install-test.ps1` or `tools\sandbox\perf-in-sandbox.ps1` on the host (sandbox only).
- Never close the user's own Armkro processes; tests use their own data folders (`ARMKRO_DATA_DIR`).
- The user's PC is a 2-core laptop they also use. **Long benchmarks only when the user says the PC is free (usually at
  night)**, and nothing else may run meanwhile (CPU contention spoils the numbers and made a screen-reading E2E test
  fail on 2026-12-05).

## Current state (2026-12-21)

- **Public launch 0.6.1 (2026-12-21):** github.com/arme-arme/Armkro is public, release v0.6.1 (unsigned Setup exe,
  zip, APK, update files and stable-name copies `Armkro-Setup.exe`, `Armkro-win-x64.zip`, `Armkro-android.apk` that the
  website links to; every release must upload those too). Armkro 0.6.1 reads the public releases without `gh`.
- **Code signing (SignPath Foundation):** being applied for. The GitHub "Release build" workflow builds Armkro.exe and
  the installer from `main` and has SignPath steps that stay off until the repository has `SIGNPATH_*` variables and
  the secret. Signed releases are packaged with `tools\build-release.ps1 -ProgramDir <workflow artifact>\program`.
  Setup steps and the policy: `docs/CODE_SIGNING.md`; artifact configurations: `.signpath/`.

- **Renamed to Armkro in 0.6.0 (2026-12-21)**, released and installed on the PC. Deliberately still called Armchro:
  the Android package id `com.armchro.browser`, the signing-key folder, keystore file and alias, the Windows update
  key "Armchro Windows update signing", `%LOCALAPPDATA%\Armchro-dev` and this `C:\Armchro` folder. Never rename those.
  The data folder moves from `%LOCALAPPDATA%\Armchro` to `Armkro` by itself (junction left behind). Website: armkro.pages.dev
  (repo armkro-website).
- **Windows 0.5.1 (2026-12-20):** 0.5.0 with updated libraries. **0.5.0:** automatic updates, tab groups, vertical tabs finished. Armkro reads this repository's
  private releases through `gh`; only builds signed with the update key (a non-exportable Windows key of the user,
  `tools\sign-update.ps1`) are installed. Every release for the PC therefore needs: `tools\build-release.ps1 -PublishDir
  <scratch folder>`, then a GitHub release with the zip, `dist\armkro-win-x64.update.json` and its `.sig` (docs/BUILD.md).
- **Windows before that:** 0.3.0 is the last packaged release (`dist\Armchro-0.3.0-win-x64.zip`, build `0.3.0+src.b680a575152a`,
  unsigned; tested in Windows Sandbox). No Windows 0.4.x package has been built yet.
- **Android:** 0.4.0 released as a sideload APK (`dist\Armchro-0.4.0-android.apk`, build `0.4.0+src.c9e74a155125`). It
  predates the performance work. A 0.4.1 test APK exists (`dist\Armchro-0.4.1-android.apk`, `0.4.1+src.29ee06ae9ff6`),
  not released, installed on the user's phone.
- **0.4.0 performance work (Windows):** done and documented in `docs/PERFORMANCE_0.4.0.md` (compact rule stores,
  compiled engine cache, TieredPGO off, ...). Its one regression: the window appeared ~10% later on a first start /
  after an update (filter lists parsed while the window is built).
- **0.4.1 (in progress, not committed before 2026-12-18):** report `docs/PERFORMANCE_0.4.1.md`, CHANGELOG 0.4.1
  section. Done: allocation-light list parser (382 → 98 MB, GC pauses −75%, engine byte-identical to 0.4.0), cache read
  as a stream, build-time JSON metadata (`StoredJsonContext`), phone test, Linux server engine test, 258/258 unit tests,
  protection check in the running app.

## Open work (in this order)

1. **Night run** (only when the user says the PC is free; ~3 h):
   `powershell -ExecutionPolicy Bypass -File tools\perf\run-041-night.ps1`
   - reruns, alone, the E2E test `Review_ShowsThePanel_FromABackgroundTabAndFromAClosedTab` (failed once because the
     Sandbox window covered the screen region it reads; not counted as passed yet);
   - the three-round alternating benchmark 0.4.0 vs 0.4.1 (`tools\perf\run-041-bench.ps1`): first start of a new
     profile, normal start, first start after an update, 5 restored tabs, first page, memory, scenarios;
   - the 3 GB Windows Sandbox run (`tools\sandbox-perf.ps1 -InstallWebView2`).
   Ask the user to keep the PC awake and unused.
2. Merge and compare: `tools\perf-merge.ps1 -Rounds r1,r2,r3 -Out merged`, then
   `tools\perf-compare.ps1 -Results merged -A v040 -B v041`. Results land in
   `%LOCALAPPDATA%\Armchro-dev\perf\results\041\bench`. Answer in the report: is 0.4.0's first-start window regression
   gone? Copy the curated results into `benchmarks/perf-0.4.1/`.
3. Update `docs/PERFORMANCE_0.4.1.md` (its "Status" and "Remaining bottlenecks" say what is still unmeasured),
   CHANGELOG, README.

## Layout

```
src/Armkro.Core      Engine-independent: settings, profiles, SQLite data, filter engine (Privacy/), JSON store
src/Armkro.App       Windows app (WPF + WebView2); Testing/ = test-build-only automation pipe (ARMKRO_TESTHOOKS)
src/Armkro.Android   Android app
tests/Armkro.Tests   Unit tests (xUnit), 258 in 0.4.1
tests/Armkro.E2E     End-to-end tests driving the real app (41), need an interactive desktop
tests/Armkro.Perf    Benchmark harness (startup, scenarios, filters, parse-profile, engine-dump, protection-check, ...)
tests/Armkro.EngineBench  parse-profile / engine-dump for any OS (used on the Linux server)
tools/                build-release, build-android, perf-bench/merge/compare, sandbox-test, sandbox-perf, perf/ scripts
docs/                 ARCHITECTURE, BUILD, TESTING, PERFORMANCE_0.4.0/0.4.1, release reports, roadmap
benchmarks/           Curated benchmark results and the fixed filter-list snapshot (fixtures-2026-12-04/)
```

## Commands

```powershell
dotnet test tests/Armkro.Tests -c Release                                   # unit tests
dotnet build src/Armkro.App -c Debug -p:ArmkroTestHooks=true -o tests\.e2e-app
powershell -ExecutionPolicy Bypass -File tools\build-update-test.ps1         # two builds for the update E2E tests (~4 min)
dotnet test tests/Armkro.E2E                                                # E2E (~15 min, opens windows)
powershell -ExecutionPolicy Bypass -File tools\build-release.ps1             # Windows release zip (verifies no test hooks)
powershell -ExecutionPolicy Bypass -File tools\build-android.ps1             # signed Android APK (private .NET SDK)
```

Benchmark builds: `dotnet publish src/Armkro.App -c Release -o <dir> -p:ArmkroTestHooks=true` (test build) and
`... -r win-x64 --self-contained true -p:ArmkroTestHooks=false` (release); check releases with
`tools\verify-release.ps1`. Test builds also write a startup trace with `ARMKRO_STARTUP_TRACE=<file>`.

## Outside the repository (on the user's PC)

- `%LOCALAPPDATA%\Armchro-dev\perf\`: `builds\` (0.3.0, 0.4.0 and 0.4.1 release + test builds used by every
  comparison, ~2.4 GB), `results\` (all raw results), `fixtures\` (the list snapshot; same as
  `benchmarks/fixtures-2026-12-04/`), `src040\` (archived 0.4.0 sources), `core040\`/`core041\` (engine DLLs).
  If the builds are missing, rebuild them from the matching sources and say so in the report.
- `%LOCALAPPDATA%\Armchro-dev\dotnet10`: private .NET SDK with the Android workload (Android builds only).
- `%LOCALAPPDATA%\Android\Sdk`: Android SDK, `platform-tools\adb.exe`. Emulator AVD `Armkro_Test_API35`.
- `dist\`: release packages, APKs, sandbox results (not in git: too large).

## Test devices the user offered

The phone and the home server, their addresses, SSH details and the rules for using them are kept in
`CLAUDE.local.md` (git-ignored, on the user's PC only) and in the project's memory. Never write them into a
tracked file. In short: on the phone the user taps every install prompt themselves; on the server work only
inside your own `mktemp -d` folder in /tmp, delete it after each run, keep runs short and run with `nice -n 10`.

## Pitfalls learned

- Single benchmark runs vary a lot (10 tabs: 7.7 s vs 12.9 s): only trust three alternating rounds.
- Defender scans a freshly written exe: the harness does an unmeasured priming start.
- `git diff --no-index` exits with 1 when files differ (normal).
- Windows PowerShell 5.1 reads scripts without a BOM as ANSI: keep tool scripts ASCII.
- The session scratchpad folder gets wiped: keep scripts in `tools\perf\`.
- Screen-reading E2E tests fail if another window (e.g. Windows Sandbox) covers the app, or if the screen is off: the
  engine then never draws its download panel (blank panel, 2026-12-20). The E2E harness wakes the screen at each start.
