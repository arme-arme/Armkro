# Performance investigation (0.2.0)

> **0.4.0:** see [PERFORMANCE_0.4.0.md](PERFORMANCE_0.4.0.md) for the measured 0.3.0 baseline, the changes made
> for 0.4.0 and the comparison under identical conditions. The new benchmark harness (`tests/Armchro.Perf`,
> `tools\perf-bench.ps1`, `tools\perf-compare.ps1`) replaces the manual measurements below for comparing versions.

This page records what was measured, what was changed because of it, and what was tried and rejected.
All numbers come from one development PC: Intel Core i7-7500U (2 cores / 4 threads), 11.9 GB RAM,
Windows 10 Pro 22H2, WebView2 runtime 150.0.4078.83. They are single runs unless a range is given, so
differences of a few percent are noise. Re-run the tools below on your own PC before relying on them.

## How to measure

| Tool | What it does |
|---|---|
| `tools\process-report.ps1 [-DataDir <dir>] [-SampleSeconds 5] [-Detail]` | Lists every process of one Armchro instance by role (interface, browser, renderer, GPU, network/storage/audio utility, crash handler) with private memory, working set and CPU over the sample. |
| `tools\startup-time.ps1` | Starts `Armchro.exe about:blank` three times with an existing profile and reports the time until the main window exists. |
| `tools\benchmark.ps1` | Armchro vs Chrome (and Edge if installed) with fresh profiles and the same five tabs; writes `benchmarks\results-*.md/.csv`. |
| Log (`%LOCALAPPDATA%\Armchro\Logs`) | `Startup: <phase> at +<ms> ms` lines from process start to first page loaded, database open time, filter-engine build time and size, interface memory after the full lists are loaded. |
| Performance manager (Shift+Esc) | Memory and CPU per engine process and per tab, including the interface process and its managed heap. |

"Private memory" is memory that belongs only to that process (what it actually costs the PC); "working set"
is what is currently in RAM, which Windows and Chromium can trim without freeing anything.

## Where the memory goes

Five tabs (Wikipedia, GitHub, BBC News, The Verge, YouTube), one profile, 0.1.0:

| Process role | Count | Private (MB) | Working set (MB) |
|---|---:|---:|---:|
| Renderers (one per site) | 7 | 506 | 781 |
| GPU process | 1 | 228 | 174 |
| Armchro interface (.NET, WPF, filter engine) | 1 | 201 | 254 |
| Browser process | 1 | 68 | 153 |
| Network, storage, audio utilities | 3 | 36 | 81 |
| Crash handler | 1 | 3 | 15 |
| **Total** | **14** | **1042** | **1458** |

The renderers and the GPU process are the Chromium engine itself and behave like Chrome's. The part
Armchro controls is the interface process and how many engine instances run.

## Sleeping tabs: what each level really saves

Same five tabs; the four background tabs put into each state through the WebView2 API:

| State of the 4 background tabs | Processes | Private (MB) | Working set (MB) | CPU |
|---|---:|---:|---:|---:|
| Normal | 14 | 1042 | 1458 | 0.70% |
| Asleep (`TrySuspendAsync`) | 14 | 1044 | 1273 | 0.62% |
| Low memory target (`MemoryUsageTargetLevel.Low`) | 14 | 1038 | 1014 | 0.94% |
| Unloaded (web view disposed) | 8 | 546 | 731 | 0.62% |

Findings:

- **Sleeping stops timers and scripts but does not free memory.** Private memory is unchanged; the
  working set drops ~185 MB because Windows can trim the idle pages. This matches Microsoft's description of
  `TrySuspendAsync` (script timers paused, process kept).
- **The Low memory target only moves memory to the page file** (working set −444 MB, private unchanged).
  It helps when RAM is short, but costs disk I/O when the tab is shown again.
- **Only unloading frees memory**: ~500 MB for four tabs (renderers 506 → 44 MB, GPU 228 → 198 MB).
  The tab reloads when selected again, so form contents and scroll position can be lost.

What Armchro now does with this (Settings → Performance keeps the user's intervals):

1. A background tab gets the Low memory target immediately (if enabled), is put to sleep after the sleep
   interval and unloaded after the unload interval. Pinned tabs, tabs playing audio, tabs with a permission
   prompt or running downloads are never touched.
2. New: when Windows reports 85% or more of physical memory in use, the least recently used background tab
   that has been idle for at least 5 minutes is unloaded, one tab per 30-second check, regardless of the
   unload interval. This reclaims real memory only when the PC needs it.

## WebView2 processes and profiles

0.1.0 created one WebView2 *environment* (one Chromium browser process tree) per Armchro profile. Opening a
window of a second profile with one tab:

| | Processes | Private (MB) |
|---|---:|---:|
| One profile, one tab | 7 | 419 |
| + second profile, 0.1.0 (separate environment) | 13 (+6) | 653 (+233) |
| + second profile, 0.2.0 (shared environment) | 8 (+1) | 398 (+66) * |

\* measured from a 0.2.0 baseline of 331 MB for one profile with one tab.

0.2.0 runs a single environment (`%LOCALAPPDATA%\Armchro\Engine`) and gives each Armchro profile its own
engine profile through `CoreWebView2ControllerOptions.ProfileName`. Chromium keeps cookies, local storage,
IndexedDB, cache, service workers, permissions and saved passwords separately per engine profile
(`EBWebView\WV2Profile_<id>`), so the isolation guarantee is unchanged. It was verified by setting a
persistent cookie in two profiles and reading both cookie databases afterwards: each contained only its
own profile's cookie. Deleting an Armchro profile calls `CoreWebView2Profile.Delete()`, which removes that
engine profile's data.

Private windows still use `IsInPrivateModeEnabled`, so their data stays in memory.

## Background timers and CPU

| Timer | Interval | Work |
|---|---|---|
| Background tab policy (per window) | 30 s | sleep / Low target / unload decisions, memory-pressure check |
| Maintenance (application) | 30 s | session save (skipped when nothing changed), flush blocking statistics to SQLite |
| Session save (per window) | 3 s after a change, once | writes `session.json` |
| Filter-list update check | 20 s after start, then hourly | downloads lists only when older than the update interval |
| Performance manager / privacy dashboard | 2 s / 1.5 s | only while that window is open |
| Settings window | 250 ms after an edit, once | saves settings |

All of them run at `DispatcherPriority.Background`. Measured: Armchro's interface process used **0 ms of
CPU in 60 s** with one idle tab. 0.1.0 rewrote `session.json` every 30 s even when nothing had changed;
0.2.0 compares the serialized session first.

**Minimized windows kept pages running.** WebView2 does not know that its host window is minimized. A page
with a CSS animation and a `requestAnimationFrame` loop used ~62% CPU (of all cores) in the foreground and
still ~55% after minimizing. 0.2.0 hides the active web view when the window is minimized (and gives it the
Low memory target if that setting is on); Chromium then throttles it like a background tab. Measured after
the change: ~59% visible, **0.00% minimized**. Audio and video sound keep playing; the page is shown again
immediately on restore.

## Startup

Warm start (binaries in the disk cache), existing profile with cached filter lists, one tab
(`tools\startup-time.ps1`, 3 runs each):

| | 0.1.0 | 0.2.0 |
|---|---:|---:|
| Main window shown after launch | 2.14–2.49 s | 1.36–1.54 s |
| Interface process private memory a few seconds after start | 201–209 MB | 98–112 MB |

0.2.0 phases from the log, first start of a brand-new profile with `about:blank`:

| Phase | Time after process start |
|---|---:|
| .NET runtime and WPF ready (`OnStartup`) | 233 ms |
| Services created, WebView2 runtime checked | 354 ms |
| Profile database created and opened (61 ms) | 454 ms |
| Main window XAML loaded | 1025 ms |
| Main window shown | 1334 ms |
| First web view created | 1668 ms |
| First page loaded | 1921 ms |

With the five benchmark sites as start pages the window appeared at 1.29 s and the first page finished
loading at 3.6 s. Loading the main window's XAML (~550 ms) is now the largest single phase.

What took the time, and what was done:

- **WPF's Direct3D device: ~0.8 s and ~55 MB.** WPF creates a hardware render target the first time a
  window is shown. The browser interface is simple vector content, so 0.2.0 renders it in software
  (`RenderOptions.ProcessRenderMode = SoftwareOnly`). Web pages are drawn by Chromium's own GPU process and
  are not affected. Settings → Performance → "Also draw the Armchro interface (tabs, toolbar, panels) with
  the GPU" restores the old behaviour (or set `ARMCHRO_UI_RENDER=hardware` to test without changing
  settings). Checked with a screenshot of the main window with a page loaded; it renders correctly.
- **Theme application** wrote ~45 resources one by one, each invalidating the visual tree, and ran again on
  every window activation. It now builds one dictionary, swaps it in once, and does nothing if the theme is
  unchanged.
- **Filter lists**: 0.1.0 started with the small built-in lists and built the full engine (~300,000 rules)
  only after the window was idle, so pages restored at startup were loaded with weaker filtering. 0.2.0
  starts the build immediately on a low-priority background thread (it no longer competes with the
  interface) and the first web navigation waits for it for at most 3 seconds. Measured wait: 70–420 ms;
  the full engine was often ready before the first page started.
- **Filter parsing** avoids regular expressions for the most common rule shapes (`||host^`, plain domains,
  hosts-file lines) and reads list files line by line instead of loading them whole.
- **Database check**: `PRAGMA quick_check` on every start is replaced by a check after an unclean shutdown,
  before each daily backup, and when a previous check failed. A database that SQLite cannot open is still
  detected and restored from backup on every start (unit-tested).

### Rejected: pre-warming a hidden web view

Creating a hidden WebView2 controller during startup (so the browser process and first renderer are ready
earlier) was implemented and measured. It delayed the first visible window by ~0.5 s on this 2-core PC
because the engine start competes with WPF for the CPU, and the first page was not faster overall. It was
removed; only the environment creation is started early, without a view.

## Interface process memory

| | 0.1.0 | 0.2.0 |
|---|---:|---:|
| Filter engine (managed, ~298,000 rules) | ~57 MB (≈100 MB before the compact host+path index) | ~54 MB |
| Committed managed heap after list load | ~95 MB | ~67 MB |
| Interface process private memory after start (lists loaded) | 201–209 MB | 98–112 MB |

Host-plus-path rules (most of the URLhaus malware list) are stored as small path entries under their host,
plain `||host^` rules store only a category and list index (the rule text is rebuilt when a request is
blocked), and the engine builder hands its collections to the engine instead of copying them. After the
full lists are loaded, one compacting garbage collection returns the parsing memory to Windows.

## Results after all changes

| Scenario | 0.1.0 | 0.2.0 |
|---|---:|---:|
| 5 tabs, private memory, all processes | 1042–1048 MB | 942 MB |
| 1 tab, private memory | 419 MB | 331 MB |
| Second profile window | +233 MB, +6 processes | +66 MB, +1 process |
| Animated page, window minimized | ~55% CPU | 0% |
| Main window shown after launch (warm) | 2.1–2.5 s | 1.4–1.5 s |

Against Google Chrome on the same five pages (`tools\benchmark.ps1`, fresh profiles): Armchro 0.2.0
984 MB private memory and window after 1.61 s, Chrome 868 MB and 0.65 s (Chrome's binaries were already
in the disk cache). Details in [TESTING.md](TESTING.md#performance-comparison-with-chrome-and-edge).

The 5-tab figure above (942 MB) and the benchmark (984 MB) differ because the benchmark uses a brand-new
profile whose filter lists are downloaded during the run, and pages vary from load to load.

## Not done (and why)

- **Freezing background tabs more aggressively** (e.g. sleeping after seconds): sleep saves CPU but no
  memory (see above), and Chromium already throttles timers in hidden pages.
- **Main window XAML (~550 ms)**: the next startup target. Splitting rarely used panels (library,
  downloads, find bar) into on-demand controls should help; not measured yet.
- **Process-per-site limits / renderer sharing**: WebView2 does not expose Chromium's process model
  switches safely, and reducing site isolation would weaken security.
- **Trimming the .NET runtime further** (Native AOT): WPF does not support Native AOT.
