# Testing

## Android 0.4.0

Manual check on 2026-12-04 of the APK that was released (`Armchro-0.4.0-android.apk`, build
`0.4.0+src.c9e74a155125`), on an **Android 15 emulator** (x86_64, Google APIs system image, Android System WebView
124), driven with `adb`. Pages came from a local test server on the PC. The unit tests (215) cover the shared
`Armchro.Core` code. There are no automated Android UI tests yet.

Checked and working:

- Installing the signed release APK, and installing an update over an older build (settings, theme and open tabs
  kept).
- Start page, address bar (typing an address, suggestions "Open address" / "Search with Google", Enter), links,
  system Back through the history and back to the start page.
- Ad and tracker blocking: a test page asking for four ad and tracker resources (doubleclick, googlesyndication,
  Google Analytics). All four were blocked, the shield showed 4, and the page's own script confirmed that the ad
  and analytics scripts did not load.
- Filter lists downloaded on the first start: 299,830 blocking rules active.
- New tab (the address bar gets the cursor), switching tabs, long-press menu on a link (open in a new or
  background tab, copy, share), find in page (match count 1/2).
- Menu, Settings, theme picker; Neon Night (see-through tabs, glow, frame gradient) and Synthwave (invisible tabs
  with accent underline, glow), applied immediately.
- Bookmark this page, bookmark list.
- Force-stop and restart: the open tabs come back. Start-page tabs are not saved, by design.
- No crash or unhandled exception in the device log.

Found during this check and fixed before release: pages without their own background colour were shown as black
text on the dark theme colour (web pages now get a white background, as in other browsers); the **+** button did
not put the cursor in the address bar; the glow behind the active tab's title was cut off into a box.

**Not tested on Android:** a real phone (the APK's ARM code never ran; only x86_64 did); Android 7 to 14 and 16;
public websites (only the local test pages, although the filter lists came from the internet); the
dangerous-site warning page and its "continue" link (the list matching is shared and unit tested, the Android
page is not); downloads, file uploads, full-screen video, pop-ups, links to other apps (`tel:`, `intent:`),
desktop site, clearing browsing data, certificate errors, recovery after a web content crash, screen rotation,
light themes, TalkBack and keyboard accessibility, memory and battery use.

## End-to-end tests (0.3.0)

`tests/Armchro.E2E` starts the real Armchro and drives it against a local web server on 127.0.0.1. Any
hostname works there, so `a.localhost` and `b.localhost` are different sites. The tests need an interactive
Windows session and the WebView2 Runtime, and they open Armchro windows while they run.

```powershell
dotnet build src/Armchro.App -c Debug -p:ArmchroTestHooks=true -o tests\.e2e-app
dotnet test tests/Armchro.E2E
```

The tests drive Armchro through a local automation pipe that exists **only** in this test build
(`ARMCHRO_TESTHOOKS`, `src/Armchro.App/Testing`). Release builds are checked by `tools/verify-release.ps1`
(run automatically by `tools/build-release.ps1`) to contain none of it. Each test uses its own temporary
data folder, so a running Armchro is not affected. User typing is simulated as trusted input through the
engine's DevTools input commands.

| Test class | Covers |
|---|---|
| `ProfileIsolationTests` | Cookies (script and HTTP), localStorage, sessionStorage, IndexedDB, Cache Storage, service workers, permissions, HTTP auth and HTTP cache isolated between profiles and private windows. Private data is gone after the window closes. Passwords from addresses are not stored. Profile deletion, including files in use. |
| `DownloadSecurityTests` | About 130 disguised and risky names, MIME types and contents (bidirectional and zero-width characters, Hangul fillers, padding, look-alikes, NFD, ADS, traversal, reserved names, 92 risky types). SmartScreen held downloads and Review (also from a background or closed tab, checked on screen). Defender (EICAR) blocks. Confirmation before opening. Private-window downloads. |
| `AdBlockingTests` | Requests from iframes (same and cross site), dedicated and shared workers, and service workers. Restored tabs waiting for the full lists. First run downloads lists at once and says protection is limited, and the notice closes once the lists are active; a failed first download is named in a warning that closes after a later successful download. Failed list update keeps the last good list. |
| `UnsavedWorkTests` | Typed text (textarea, rich-text editor, cross-site iframe) is not lost when closing a tab or window or unloading from the menu, and is skipped by timer and memory-pressure unloading, also after sleeping. |
| `PrivacyTests` | Search suggestions: no cookies, no shared connections between profiles, no version in the user agent. |
| `PortableTests` | Copies with different data folders run side by side; same folder forwards. |
| `CrashRecoveryTests` | A page's process ended from outside (only that tab shows the crash panel; typed text in other tabs and profiles kept; graphics process restart harmless), the browser process ended (all tabs and windows kept, pages reload, blocking works afterwards), three failures in a minute (no restart loop), a frozen page (closing asks), a missing WebView2 Runtime (message, exit code 2, no data written). |
| `ProfileCleanupTests` | Deleting profiles with files in use, links into another profile, Armchro ended in the middle of a deletion, and a damaged pending-deletion list: the other profiles' files, cookies and storage are never touched; everything left is finished at a later start. |
| `AccessibilityTests` | Every control of the main window, its pop-ups, download rows, warning bars and tabs has a name (read through UI Automation peers, as screen readers do), is reachable with the keyboard and shows a focus ring; Tab and Shift+Tab through the toolbar. |
| `DataCompatibilityTests` | A profile made by the real 0.2.0 release keeps its cookie, site storage, history, settings and open tab in 0.3.0, and 0.2.0 still opens the data after a rollback. |
| `InstallerTests` | `install.ps1` / `uninstall.ps1` in a sandbox (temporary folders, throw-away registry key): install, update, downgrade refusal, rollback, damaged package, broken signature, signed → unsigned refusal, failed replacement undone, uninstall reporting, user data kept, foreign startup entry kept, missing browser engine reported (no entry, or an entry whose files are missing, as in Windows Sandbox). |
| `ThemeTests` | Tab look applied while Armchro runs: the default theme keeps solid tabs; a custom theme with invisible tabs, the neon themes (see-through tabs, glow, accent title, frame gradient) and vertical tabs (accent bar) are drawn as set, and switching back leaves nothing of the neon look behind. (After 0.3.0.) |
| `UpdateTests` | Automatic updates with two real single-file builds (`tools\build-update-test.ps1` makes them first; the release comes from a folder and is signed with a test key): download, backup, replacement, restart with the same tabs and sign-ins, going back; a new build that cannot start is undone by itself; a changed package or a description signed with another key is refused. Not covered: the download from GitHub through `gh`. (0.5.0) |
| `TabGroupTests` | Tab groups as the strip shows them: making, folding, moving tabs and groups, new and reopened tabs, restart; vertical list with titles and as icons. Dragging is tested through the code a drop calls, not with the mouse. (0.5.0) |
| `SmokeTests` | Start, load a page, shut down cleanly. An address entered while the tab's page is still being created (right after startup and after Ctrl+T) is opened. That test was added in 0.4.0 and fails on 0.3.0. |

`ManualSession` is not a test: with `ARMCHRO_E2E_MANUAL_DIR` set it keeps a test server and the test build
running for checks done by hand (SmartScreen's own Keep/Delete buttons), reading commands from `cmd.txt` and
writing the download state to `state.json` in that folder.

Test-data note: test downloads contain plain text by default. An earlier payload that started with a fake
program header (`MZ...`) was classified by Microsoft Defender's machine-learning model as
`Trojan:Script/ObfusScript.A!ml` and quarantined, which made unrelated download tests time out. Tests that need
real program bytes use a Microsoft-signed Windows program; the antivirus test uses the EICAR test string,
assembled at run time.

## Clean-Windows installation test (Windows Sandbox)

`tools\sandbox-test.ps1` runs the release package in Windows Sandbox, a fresh, throw-away Windows (Windows 10/11
Pro or Enterprise; enable the optional feature "Windows Sandbox" as administrator and restart once):

```powershell
powershell -ExecutionPolicy Bypass -File tools\sandbox-test.ps1
```

Inside the sandbox, `tools\sandbox\clean-install-test.ps1` records which prerequisites exist (WebView2 Runtime,
Edge, .NET), installs the package with `install.ps1` (and records whether it reported the runtime or said that
Armchro cannot start yet), starts Armchro on example.com (it downloads the real filter
lists), closes it, starts it again (session restore), uninstalls it with `-RemoveUserData` and checks what is
left. Results (log, screenshots, Armchro's logs, `summary.json`) are written to `dist\sandbox-results\<time>`.
If the sandbox has no WebView2 Runtime, the test records Armchro's message; `-InstallWebView2` lets it download
Microsoft's runtime bootstrapper inside the sandbox (signature checked) and test again. Never run
`clean-install-test.ps1` outside the sandbox: it installs into and removes data from the real user profile.

## Performance benchmarks (0.4.0)

`tests/Armchro.Perf` measures startup, 1, 5 and 10 tabs, two profiles, sleeping and unloaded tabs, CPU (idle, page
loads, a 200 MB download, tab switching, a minimized animation), low memory, opening and closing a tab 100 times,
30 minutes idle and a one-hour browsing session. It also benchmarks the ad-blocking engine on its own and checks that
two versions give the same result for every request of a 72,000-request set.

```powershell
powershell -ExecutionPolicy Bypass -File tools\perf-bench.ps1 -PrepareFixture -HooksExe <test build>\Armchro.exe   # once
powershell -ExecutionPolicy Bypass -File tools\perf-bench.ps1 -Label v040 -ReleaseExe <release>\Armchro.exe -HooksExe <test build>\Armchro.exe -Scenarios tabs,profiles,sleep,cpu,lowmem,churn,idle,browse
powershell -ExecutionPolicy Bypass -File tools\perf-compare.ps1 -A v030 -B v040
```

Single runs vary (opening 10 tabs took 7.7 s in one run and 12.9 s in another run of the same 0.3.0 build), so
the published comparison repeats startup and the scenario suite three times per version, alternating the order, and
merges the rounds into medians. `spread.md` shows the lowest, median and highest value per round:

```powershell
powershell -ExecutionPolicy Bypass -File tools\perf-merge.ps1 -Rounds r1,r2,r3 -Out merged
powershell -ExecutionPolicy Bypass -File tools\perf-compare.ps1 -Results merged -A v030 -B v040
```

The four protection lists are also checked in the running app (test build): random samples (fixed seed) of their
host and host+path rules are requested as images, and URLhaus and phishing addresses are also opened as pages, which
must show the warning page. This runs on a first start and on the next start (compiled engine cache). Every host
name resolves to a local test server, so an address that is not blocked reaches that server and nothing leaves
the PC. `--no-lists true` is the negative control: without the lists, every sample must reach the server.

```powershell
dotnet tests\Armchro.Perf\bin\Release\net10.0-windows\Armchro.Perf.dll protection-check --exe <test build>\Armchro.exe --label v040 --out <dir> --fixture <list snapshot>
```

Results and method: [PERFORMANCE_0.4.0.md](PERFORMANCE_0.4.0.md); raw results in `benchmarks/perf-0.4.0`.

Added for 0.4.1 ([PERFORMANCE_0.4.1.md](PERFORMANCE_0.4.1.md)):

| Command | What it measures |
|---|---|
| `startup ... --update 3` | Also starts after an "update": the data folder has a compiled filter cache whose key no longer matches, so the lists are parsed (as after installing another Armchro version). |
| `parse-profile --core <Armchro.Core.dll>` | The app's filter-engine start paths (`FilterListManager.BuildEngine` without a cache, the cache write, the start with a cache) for any version, in process: time, allocations, garbage collections and pauses, and the allocating types (sampled from the runtime's allocation events). |
| `engine-dump --core <Armchro.Core.dll>` | Every rule of the engine built from the four lists, fresh and from its cache, as text. Two versions with identical dumps contain the same rules in the same order. |
| `window-cost --exe <test build>` | The first main window's XAML load against later windows in the same process (one-time costs). |
| `ui-thread --exe <test build> [--env NAME=value]` | The interface thread's CPU during the CPU scenario's 10 page loads, repeated in one session. |
| `tests/Armchro.EngineBench` | `parse-profile` and `engine-dump` for any OS (no WPF), e.g. `dotnet publish tests/Armchro.EngineBench -r linux-x64 --self-contained` and run against an `Armchro.Core` built for `net10.0`. |
| `tools\sandbox-perf.ps1 [-InstallWebView2]` | Startup and tab benchmarks of 0.4.0 and 0.4.1 in Windows Sandbox with 3 GB of RAM (the sandbox downloads Microsoft's WebView2 Runtime only with `-InstallWebView2`). |

Test builds also write a startup trace when `ARMCHRO_STARTUP_TRACE=<file>` is set (`{pid}` is replaced by the
process id): every method compiled at run time, every type and assembly loaded, with the startup phase it fell in
(`src/Armchro.App/Testing/StartupTrace.cs`). Release builds contain none of it.

## Automated unit tests

0.4.1: 258 tests. The 19 new ones compare the parser's fast paths with the general parser line for line (edge cases
around every boundary of the fast paths, and 20,000 random rules, in both list orders), the new compact-store
builders with the 0.4.0 constructors, list files read in blocks with `File.ReadLines` (line endings, byte order
marks, lines longer than the buffer), the stored files written and read with build-time JSON metadata against the
reflection resolver, and a damaged compiled cache whose length fields must not be trusted.

0.4.0: 239 tests. The 24 new ones compare the compact rule stores and the allocation-free third-party check with
straightforward reference implementations on randomized rules and requests, and check the compiled engine cache: a
loaded engine behaves exactly like a freshly built one; a damaged, truncated or foreign cache is never used; the key
changes with list content, name, category and order; and the list manager writes, uses and rebuilds the cache.

The 0.3.0 description: `dotnet test tests/Armchro.Tests` ran 213 xUnit tests against `Armchro.Core`: the 108 tests of 0.2.0 (one
deliberately changed: invisible characters in file names now become a visible `_` instead of being removed)
and 105 new ones (9 of them from the release-readiness phase) for URL credential stripping, download risk analysis and sanitizing, filter-list validation
and updates, profile deletion (links, partial deletion, write-ahead marking, unsafe ids), tab lifecycle rules and cookie-less HTTP clients. The 108 tests from 0.2.0:

| Area | What is covered |
|---|---|
| Filter engine | `||host^` anchoring, compact `||host/path` rules (separators, end anchors, subdomains), hosts files and domain lists, wildcards, separators, start/end anchors, exceptions, `$important`, `$third-party` / `$~third-party`, resource types, `$domain=`, top-level documents never blocked by ad rules, malicious lists blocking documents, category switches, unsupported-rule skipping, non-HTTP URLs, page-level exceptions, element hiding (generic, specific, exceptions, entity rules), CSS-injection protection, built-in lists, token index, 20k lookups against 100k rules within 2 s |
| Address bar | URL vs search decisions (domains, ports, IPv4/IPv6, localhost, file paths, schemes, `javascript:` never executed, URLs with spaces, `data:` URLs, `armchro://`), Google default, custom engine validation |
| Domains | registrable domain, third-party decisions, site lists, input normalisation |
| Data | history record/search/suggest/top sites/delete, duplicate visit suppression, LIKE escaping, bookmarks CRUD and move rules, Netscape HTML export/import round trip, `javascript:` bookmarks rejected on import, permissions, downloads, security events, block statistics, database backup and automatic recovery from a corrupted file (also when the full integrity check is skipped) |
| Settings | JSON round trip, damaged JSON recovery, backup zip export/import, theme validation and import errors, default filter lists |
| Security | download risk analysis, removal of right-to-left-override and other disguise characters from file names, Defender exit-code interpretation, a real Defender scan of a harmless file (never reported as a threat), Mark of the Web written to a file |

## Manual verification of 0.2.0 (2026-12-03)

Changes in 0.2.0 were checked by running the release build:

- Profile isolation with the shared engine: a persistent cookie set in profile "Work" and another in
  profile "School"; after closing Armchro each engine profile's cookie database contained only its own
  cookie.
- Opening a second profile's window while the first is open (one extra process, see PERFORMANCE.md).
- Interface drawn in software: screenshot of the main window with a page loaded (tab strip, toolbar,
  address bar, bookmarks bar, page content) renders correctly. Menus and secondary windows were not
  re-checked in software mode.
- Minimizing a window with an animated page: CPU drops to 0% and returns when restored.
- First start of a brand-new profile and warm starts, with the startup phase log.
- Five-tab memory measurements in normal, asleep, low-memory-target and unloaded states.
- Full filter lists active for tabs restored at startup (log shows the first navigation waiting for them).

Not verified in this pass: deleting a profile while other profiles are open (code path changed to
`CoreWebView2Profile.Delete()`), the memory-pressure unloading at 85% RAM use (would need a PC under real
memory pressure; the decision logic was reviewed, not exercised), GPU interface rendering on other GPUs.

## Manual verification of the 0.1.0 release (2026-12-03, Windows 10 22H2, WebView2 150)

Performed by driving the real application. Every item below was observed working:

- Startup with a fresh profile; filter lists downloaded in the background (EasyList, EasyPrivacy, URLhaus,
  phishing list: ~298,000 blocking and ~24,000 element-hiding rules active; engine rebuild ≈1.2 s off the UI
  thread).
- New tab page (clock, Google search box, add shortcut, most visited, customize) and its search box.
- Address bar: typing a domain (suggestions shown), Google search, `data:` URL with spaces.
- Ad/tracker blocking: Google search results page showed 14 blocked requests (12 trackers, 2 ads), shield
  panel breakdown; GitHub: 4 blocked.
- Site information: HTTPS lock, certificate (issuer, validity, TLS protocol and cipher) and permissions.
- Bookmarks: Ctrl+D popup, bookmarks bar, sidebar bookmark list.
- History: entries recorded and listed in the Library.
- Downloads: file saved, progress panel, Microsoft Defender scan result "no threats found", Mark of the Web
  present on the file.
- Settings: live theme switching (dark → light → dark) including web page colour scheme, vertical tabs,
  sidebar.
- Main menu (mouse and Alt+F), tab context menu.
- Privacy dashboard (totals, categories, 14-day chart, top domains), Security center, Performance manager
  (per-process memory, putting a background tab to sleep), Network monitor (status, timing, size, remote
  address).
- Private window (banner, badge, tinted frame).
- Clean exit and session restore (tabs, active tab, maximized state), crash marker removed on exit.

Bugs found during this pass and fixed before release: main menu closing immediately when opened by mouse,
lens-shaped address bar border, HTTPS lock not shown on some pages, favicons hidden behind the fallback
icon, `data:` URLs with spaces treated as searches and their address not shown, address bar outline staying
highlighted after clicking into a page, performance manager not mapping tabs after cross-site navigation,
add-shortcut form staying open on the new tab page.

Not verified in this pass: signing in to a real Google account, camera/microphone permission prompts on a
real site, HTML5 video full screen, profile deletion while its windows are open, the installer on a second PC.

## Performance comparison with Chrome and Edge

`tools/benchmark.ps1` starts each browser with a fresh temporary profile and the same five tabs, waits
45 s, samples CPU for 30 s and sums private memory and working set of every process of that browser
instance. Results are written to `benchmarks/`.

```powershell
powershell -ExecutionPolicy Bypass -File tools\benchmark.ps1
```

### Results for 0.2.0 (2026-12-03)

Same PC and method as below. Microsoft Edge is not installed as a browser on the test PC (only its
WebView2 runtime), so it could not be measured.

| Browser | Startup (s) | Processes | Private memory (MB) | Working set (MB) | Idle CPU (%) |
|---|---:|---:|---:|---:|---:|
| Armchro 0.2.0 | 1.61 | 14 | 984 | 1024 | 0.69 |
| Google Chrome | 0.65 * | 18 | 868 | 1493 | 0.78 |
| Armchro 0.1.0 (earlier run) | ** | 14 | 1030 | 1071 | 0.81 |

\* Chrome was already running with the user's normal profile, so its binaries were in the disk cache.
\*\* The 0.1.0 run's startup value (5.3 s) is not comparable: the script then enumerated all Windows
processes through WMI on every 100 ms poll, which takes about a second on this PC while a browser starts.
The script now polls the launched process directly. A second 0.2.0 run with the old poll measured 976 MB
private memory (startup value discarded for the same reason).

- Armchro uses ~116 MB more private memory than Chrome for the same five pages (0.1.0: ~150 MB more). The
  engine processes are comparable because they are the same Chromium; the difference is Armchro's own
  process (.NET runtime, WPF and ~54 MB of filter rules). The working set is ~470 MB lower than Chrome's.
- Startup: Armchro's window appears ~1 s later than Chrome's. Phase breakdown and what was changed:
  [PERFORMANCE.md](PERFORMANCE.md).

### Results for 0.1.0 (2026-12-03)

Intel Core i7-7500U, 11.9 GB RAM, Windows 10 Pro; 5 tabs (Wikipedia, GitHub, BBC News, The Verge, YouTube);
fresh temporary profiles; 45 s settle, 30 s CPU sample.

| Browser | Startup (s) | Processes | Private memory (MB) | Working set (MB) | Idle CPU (%) |
|---|---:|---:|---:|---:|---:|
| Armchro 0.1.0 | 5.3 * | 14 | 1030 | 1071 | 0.81 |
| Google Chrome | 0.69 ** | 18 | 881 | 1498 | 1.64 |

\* Measured with the old polling method (see above) on the first launch of a freshly built executable.
Repeated launches with an existing profile measured 1.48–1.59 s to a visible window (`tools\startup-time.ps1`).
\*\* Chrome was already running with the user's normal profile, so its binaries were in the disk cache.

Interpretation of the 0.1.0 run, without overstating it:

- Armchro uses about 150 MB more private memory than Chrome for the same pages. Most of the difference is
  Armchro's own process (.NET runtime, WPF interface, and ≈57 MB of filter rules for ≈300,000 blocking
  rules); its page processes are comparable to Chrome's because they are the same Chromium engine.
- Armchro's working set was about 430 MB lower, and idle CPU was lower in this run (ad and tracker requests
  are not loaded at all), but a single run is not statistically meaningful.
- Startup is slower than Chrome's. Measured improvements made during this release: deferring the full
  filter-engine build until the window is idle and switching to an uncompressed ReadyToRun executable took
  warm startup from ≈2.2–2.8 s to ≈1.5 s; compact storage of malware URL rules and removing duplicated rule
  text took the Armchro total from 1140 MB to 1030 MB private memory in the same benchmark.

Warm-start measurement: `tools\startup-time.ps1` starts `Armchro.exe about:blank` three times with an
existing profile and times how long until the main window exists.

Video playback, download and long background workloads are not part of the automated script; run them
manually with the Performance manager and Windows Task Manager side by side.
