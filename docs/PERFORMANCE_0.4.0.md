# Performance work for 0.4.0 (Windows)

The goal was to improve speed and memory without giving up security, privacy, profile isolation, compatibility or
functionality. Every change below was made because a measurement pointed to it, and it was measured again afterwards.
Five ideas that did not help in the measurements were dropped (see "Measured and rejected").

All numbers are from one PC: Intel Core i7-7500U (2 cores, 4 threads), 11.9 GB RAM, Windows 10 Pro 22H2, WebView2
Runtime 150. Percent CPU is a share of all 4 logical CPUs unless a row says "of one CPU".

## How it was measured

- **Benchmark harness:** `tests/Armchro.Perf`, run with `tools\perf-bench.ps1`, repeated rounds merged with
  `tools\perf-merge.ps1`, and compared with `tools\perf-compare.ps1`.
  - It starts the real Armchro and drives it through the test builds' automation pipe.
  - It measures the whole process tree: Armchro.exe plus every WebView2 process of that data folder.
  - For each process it records private memory, working set, private working set, CPU time, handles, GDI and USER
    objects, and CPU per thread of Armchro.exe.
- **Identical conditions for both versions:**
  - every run starts a new temporary data folder;
  - every run uses the same snapshot of the four real filter lists (EasyList, EasyPrivacy, URLhaus, Phishing URL
    Blocklist: 299,848 network rules and 24,178 element-hiding rules);
  - every run loads the same synthetic but realistic sites from a local server. Each page has 60 image cards, a
    script-built 1,500-row table, a 1-second live ticker, a tracker beacon every 10 seconds, and ad and tracker
    requests that Armchro's built-in lists block, so nothing leaves the PC.
  - Each site has its own host name, so it gets its own renderer process, as real sites do.
- **Builds compared:**
  - 0.3.0: the shipped exe (`dist\Armchro-0.3.0-win-x64.zip`) for startup, and a test build of the archived 0.3.0
    sources (`dist\Armchro-0.3.0-source-b680a575152a.zip`) for everything else.
  - 0.4.0: built with exactly the same settings (`dotnet publish -c Release`, self-contained, single file, ReadyToRun,
    and `-p:ArmchroTestHooks=true` for the test build).
- **Not affected by measurement:** release builds have no automation pipe. Startup is measured on them from outside
  (the main window handle) and from the app's own log (`Startup: <phase> at +<ms> ms`).
- **New diagnostics in 0.4.0:**
  - The log also records the .NET runtime's work at three startup milestones: garbage collections and their total
    pause time, allocated memory, and methods compiled at run time.
  - Test builds can report the time spent in each of Armchro's own handlers on the interface thread (`ui-perf`).
- **Engine benchmark:** the ad-blocking engine is also measured on its own (`Armchro.Perf filters`): both versions of
  `Armchro.Core.dll` are loaded side by side, and the result for every request of a fixed 72,000-request set is
  compared exactly (blocked or not, category, rule text and list). The set includes 12,000 requests at and next to
  real URLhaus and phishing path rules.

What could not be measured is listed at the end.

## Phase 1: the 0.3.0 baseline

### Startup (shipped 0.3.0 exe, warm start, median of 5)

| Phase (ms after the process was created) | 0.3.0 |
|---|---:|
| .NET runtime and WPF ready | 225 |
| WebView2 runtime checked | 291 |
| Application services created | 345 |
| Profile opened (settings, database, session) | 539 |
| Main window constructor entered | 555 |
| **Main window XAML loaded** | **1,321** |
| First layout pass | 1,480 |
| Main window shown | 1,582 |
| Full filter lists loaded | 1,706 |
| First web view created | 1,846 |
| First page loaded | 2,678 |

Loading the main window's XAML took 766 ms, half of the time until the window appeared. A test showed that most of it
was not the XAML itself. 0.3.0 does not log runtime counters, so this was measured on the 0.4.0 development build
before the engine cache existed, which still parsed the lists at every start exactly like 0.3.0:
- Started **without** the full filter lists, that build showed its window at 1,225 ms instead of about 1,520–1,560 ms.
- With the lists, its runtime counters showed why: before the window appeared, parsing the 20 MB of list text on a
  background thread had allocated 360–374 MB.
- The garbage collections this forced paused **all** threads, the interface thread included, for **256 ms** in
  total (18 ms without the lists).
- Without the lists the XAML phase took 483 ms; with them it took 532–639 ms.

### Memory by process (0.3.0, private memory, MB)

| Process role | 1 tab | 5 tabs | 10 tabs |
|---|---:|---:|---:|
| Armchro.exe (interface, filter engine) | 114.1 | 104.1 | 109.4 |
| Browser process | 47.0 | 66.6 | 92.0 |
| GPU process | 113.6 | 201.6 | 367.2 |
| Renderers | 76.6 (2) | 258.0 (6) | 491.7 (11) |
| Network, storage and other utilities | 23.3 (2) | 24.5 (2) | 25.7 (2) |
| Crash handler | 3.0 | 3.0 | 3.0 |
| **Total** | **377.6** (8 processes) | **657.9** (12) | **1,089** (17) |

In Armchro.exe:
- The filter engine kept **53 MB**.
- The rest is .NET, WPF and the window.
- After the lists were parsed, the garbage collector kept memory committed that the heap no longer used.

The GPU process grows with every open tab, even though only one tab is visible. Sleeping or unloading background
tabs did not release that memory right away; Chromium released some of it later on its own.

### CPU (0.3.0)

| Scenario | All processes | Armchro.exe |
|---|---:|---:|
| Idle, 1 tab | 0.44% | 0.20% |
| 10 page loads in a row (2.6 s) | 45.8% | **14.2%** (≈148 ms of CPU per page) |
| 200 MB download (15.5 s) | 4.7% | **4.0%** |
| 40 tab switches | 15.2% | **6.4%** |
| Animated page, window minimized | 0.16% | 0.02% |

Where Armchro.exe's CPU went while pages loaded:
- **Interface thread (all of Armchro's own handlers together): 48 ms for 10 page loads.** Checking requests took
  11.2 ms for 150 requests, history writes 5.4 ms, the navigation events about 30 ms.
- **WPF's render thread: about 5%.** Drawing the interface on the GPU instead was measured too: no gain, and 65 MB
  more memory.
- **The .NET runtime's background JIT: the rest (up to 4.5 s of CPU per 20 page loads in the first minutes).**
  ReadyToRun code is the runtime's first tier. With Dynamic PGO (the default since .NET 8), hot methods are compiled
  twice in the background, first with instrumentation and then optimized. On a 2-core PC this competed with the pages.

### The ad-blocking engine (0.3.0)

| | 0.3.0 |
|---|---:|
| Build from the lists | 525–1,024 ms, 324 MB allocated |
| Memory kept by the engine | 53 MB |
| Checking one request | **23.1 µs**, 579 bytes allocated |

Breakdown of one request check (internal timing):

| Stage | Time per request |
|---|---:|
| Plain host and host+path rules | **16.8 µs** |
| Token index (rules with options and wildcards) | 1.5 µs |
| Rules without a token (42) | 0.9 µs |
| Third-party check | 0.6 µs, 653 bytes allocated |
| Exceptions | 0.4 µs |

The cause was host+path rules. URLhaus has 160,270 of them under 5,049 hosts, including **68,091 under
raw.githubusercontent.com and 58,375 under github.com**. Every request to those hosts was compared with every rule of
the host, one by one. On Windows these checks run on the interface thread.

### Tabs, sleeping and unloading (0.3.0, 5 tabs, the 4 background tabs changed)

| State | Private memory | Working set |
|---|---:|---:|
| All awake | 668.7 MB | 742.8 MB |
| Asleep (`TrySuspendAsync`) | 664.8 MB | 623.2 MB |
| Unloaded (web view closed) | 504.8 MB | 631.7 MB |

- Sleeping stops timers and scripts but frees no private memory; only unloading does.
- Waking a sleeping tab took 57 ms; reloading an unloaded tab 866 ms.
- The automatic policy (sleep after 15 min, unload after 120 min) and the low-memory policy (unload one idle
  background tab per check at 85% memory use or more) worked as designed: 8 tabs went from 881.8 to 386.6 MB in
  7 checks.

### Leaks (0.3.0)

Opening, loading and closing a tab 100 times:
- Armchro.exe stayed at 103–114 MB, about 660 handles, 23 GDI and 37–43 USER objects.
- The number of engine processes returned to 8.
- No leak was found.

### A bug found by the benchmarks

An address entered while a tab's page was still being created (right after startup or Ctrl+T) was lost: the tab
opened the new tab page instead. This was found because the benchmark navigated a fresh tab immediately. It is fixed
in 0.4.0 and covered by a new end-to-end test, which fails on 0.3.0 and passes on 0.4.0.

## Phase 2: what was changed

The exact code changes are in [changes-0.3.0-to-0.4.0-performance.diff](changes-0.3.0-to-0.4.0-performance.diff):
14 product files, against the archived 0.3.0 sources. Tests and benchmark tools are not included in it.

| Change | Files | Measured effect |
|---|---|---|
| Plain host rules stored as one ASCII array with a hash table; host+path rules sorted per host and found by binary search for paths that are prefixes of the request. When several rules match, the first one added still wins (same list, category and rule text). | `Core/Privacy/CompactRuleSets.cs` (new), `FilterEngine.cs` | Request check **23.1 → 2.7 µs**; engine memory **53 → 28.9 MB**; identical results for all 72,000 requests |
| Third-party check without string splitting for ASCII host names (exactly the old result otherwise) | `Core/Navigation/DomainUtils.cs`, `NetworkFilter.cs` | Allocation per request check 579 → 194 bytes |
| Compiled engine cache: the ready-made host and path rule arrays are stored on disk, and only the remaining ~30,000 rules are parsed at startup. Used only if a SHA-256 key matches: the exact Armchro.Core build, the format, and each enabled list's name, category, order and content. The file carries its own SHA-256, so a damaged or foreign cache is rebuilt. | `Core/Privacy/EngineCache.cs` (new), `FilterListManager.cs`, `FilterEngine.cs` | Engine ready in **183 ms instead of 720 ms**, 62 MB allocated instead of 362 MB; startup GC pauses **256 → 67 ms**; identical results |
| The compiled cache is written after the new engine is in use, on a low-priority thread. Writes are serialized, and a write is skipped if a newer engine was built meanwhile. | `Core/Privacy/FilterListManager.cs` | First start, first page: writing the 19 MB cache and its SHA-256 before using the engine had made it 3,700 ms against 0.3.0's 3,418 ms (3 starts each); afterwards 3,466 against 3,524 ms (9 each) |
| After the lists are loaded, an aggressive full collection also returns free memory to Windows | `App/Services/AppServices.cs` | Committed managed memory after startup 91 → 33 MB |
| No instrumented middle tier for hot code (`TieredPGO=false`) | `App/Armchro.App.csproj` | Armchro.exe CPU for 20 page loads 4.5 s → 1.2 s once warm; same startup time |
| An address entered while the page is created is no longer lost (bug fix) | `App/Windows/MainWindow.Tabs.cs` | Correctness; new end-to-end test |
| Diagnostics: runtime counters in the startup log; per-handler timing in test builds; `runtime` and `ui-perf` test commands | `App/Infrastructure/StartupTimer.cs`, `UiPerf.cs` (new), `Testing/TestHooks.cs` | No cost in release builds |

Things that stayed unchanged because they did not need changing:
- No security check, filter category or list was removed or weakened.
- SmartScreen, the dangerous-site lists, profile isolation (one engine profile per Armchro profile) and hardware
  acceleration for web content are unchanged.

### Measured and rejected

| Idea | Result |
|---|---|
| Draw the interface with the GPU | Same CPU while pages load (13.9% vs 14.2%), 65 MB more memory. Kept the software interface (web pages still use the GPU). |
| Turn tiered compilation off completely | Least CPU after startup, but with the engine cache in place the window appeared 156 ms later (more methods compiled fully optimized at startup). `TieredPGO=false` gives most of the CPU saving without that cost. |
| Pre-warming a hidden web view | Rejected in 0.2.0 already (delayed the window by about 0.5 s on this PC). |
| On a first start, parse the lists at normal instead of below-normal priority while the window is built | The 500–600 ms stalls of the interface thread disappeared (0 of 12 starts instead of 5 of 12), but the parse then competed with the interface thread: window 1,600 → 1,672 ms, first page 3,495 → 3,620 ms (12 first starts each). |
| On a first start (no compiled cache file), parse the lists only after the window is shown, at below-normal priority | Window visible 1,573 → 1,284 ms, but a stall then delayed its first drawing (2,031 ms), and the first page came later (3,505 → 3,789 ms). 12 first starts each. |
| The same at normal priority | The best startup numbers: window visible **1,573 → 1,280 ms**, window first drawn **1,989 → 1,437 ms**, and steady (1,257–1,318 ms instead of 1,435–2,496 ms); the first page 3,505 → 3,711 ms (12 first starts each). It was built, passed all 239 unit and 41 end-to-end tests and the protection check, and was measured against 0.3.0 in three more alternating rounds. There, the scenario that opens sites right after a first start got clearly slower: opening 1, 5 and 10 tabs took 2,352, 5,161 and 8,666 ms against 0.3.0's 1,837, 4,337 and 7,702 ms (for 1 and 5 tabs every 0.4.0 round was slower than every 0.3.0 round). The lists were ready about 0.5 s later, and the work that follows them (writing the cache, returning memory to Windows) moved into the first page loads. **Rejected:** the first start is rare, and an empty window shown 0.3 s sooner is worth less than sites that load 0.5–1 s later. |

## Phase 3: 0.3.0 versus 0.4.0

How the comparison was run:

- Same PC, same list snapshot, same local sites; nothing else was running.
- Each version was measured in **three rounds, alternating the order** (0.4.0 first in rounds 1 and 3, 0.3.0 first
  in round 2), so that slow drift of the PC affects both equally.
- Scenario values are the **median of the three rounds**. Startup values are the median of all launches: 9 first
  starts, 15 warm starts and 9 starts with 5 restored tabs per version (`tools\perf-merge.ps1`).
- Builds: the final 0.4.0 code for startup and every scenario, except the 30 minutes idle and the 60-minute browsing
  session. Those ran once per version (1.5 hours each), with a 0.4.0 build from before the last change (the compiled
  cache is now written after the new engine is in use). That change affects only the first seconds of a first
  start, and both scenarios measure long after it.
- Raw results, every round and the rejected startup experiments: [benchmarks/perf-0.4.0](../benchmarks/perf-0.4.0).

### Summary

| | 0.3.0 | 0.4.0 | change |
|---|---:|---:|---:|
| Ad-blocking check per request (engine benchmark, identical results) | 23.1 µs | 2.7 µs | **−88%** |
| Memory kept by the filter engine | 53 MB | 28.9 MB | **−45%** |
| Window visible, warm start | 1,429 ms | 1,266 ms | **−11%** |
| Window visible, 5 restored tabs | 1,639 ms | 1,371 ms | **−16%** |
| First page loaded, warm start | 2,502 ms | 2,335 ms | **−7%** |
| Armchro.exe private memory with 1 / 5 / 10 tabs | 112 / 100 / 111 MB | 78 / 75 / 76 MB | **−31% / −25% / −32%** |
| Private memory of all processes with 1 / 5 / 10 tabs | 364 / 665 / 1,084 MB | 337 / 655 / 1,050 MB | −7% / −2% / −3% |
| Armchro.exe CPU: 10 page loads | 12.6% | 11.3% | −10% |
| Armchro.exe CPU: 40 tab switches | 6.5% | 2.0% | **−69%** |
| Armchro.exe CPU: 200 MB download | 4.4% | 3.3% | −26% |
| Armchro.exe CPU: 30 minutes idle with 5 tabs | 0.029% | 0.009% | **−69%** |
| Page load time, tab switch time, waking or reloading a tab | | | same |
| Window visible, first start of a new data folder | 1,534 ms | 1,689 ms | **+10%** (regression) |

Most of the memory in the process tree belongs to Chromium's processes (GPU process and one renderer per site),
which Armchro does not control; the saving is in Armchro's own process.

### Startup

Release builds; medians of 15 warm starts, 9 starts with 5 restored tabs and 9 first starts per version.

| | 0.3.0 | 0.4.0 | change |
|---|---:|---:|---:|
| Window visible, warm start | 1,429 ms | 1,266 ms | **−11%** |
| Window visible, 5 restored tabs | 1,639 ms | 1,371 ms | **−16%** |
| Window visible, first start of a new data folder | 1,534 ms | 1,689 ms | **+10%** (see "Regressions") |
| Window first drawn, warm start | 1,523 ms | 1,349 ms | −11% |
| First page loaded, warm start | 2,502 ms | 2,335 ms | **−7%** |
| First page loaded, 5 restored tabs | 2,517 ms | 2,299 ms | **−9%** |
| First page loaded, first start | 3,524 ms | 3,466 ms | −2% |
| Armchro.exe private memory 8 s after the first page, warm start | 111.9 MB | 65.4 MB | **−42%** |
| Armchro.exe private memory, 5 restored tabs | 111.6 MB | 66.5 MB | **−40%** |
| Armchro.exe private memory, first start | 111.2 MB | 71.7 MB | −36% |
| All processes, private memory 8 s after the first page, warm start | 355.4 MB | 310.7 MB | −13% |

Warm-start phases (median, ms after the process was created):

| Phase | 0.3.0 | 0.4.0 |
|---|---:|---:|
| .NET runtime and WPF ready | 223 | 223 |
| WebView2 runtime checked | 291 | 296 |
| Application services created | 345 | 352 |
| Profile opened | 520 | 480 |
| Main window constructor entered | 543 | 501 |
| Main window XAML loaded | 1,145 | 1,020 |
| First layout pass | 1,343 | 1,182 |
| Native window created | 1,389 | 1,225 |
| Main window shown | 1,450 | 1,278 |
| Full filter lists loaded | 1,554 | 1,386 |
| First web view created | 1,715 | 1,561 |
| First page loaded | 2,502 | 2,335 |

0.4.0 runtime counters (0.3.0 does not log them), median:

| | Warm start | First start |
|---|---:|---:|
| Allocated until the window is shown | 90 MB | 333 MB |
| GC pauses until the window is shown | 64 ms | 282 ms |
| GC pauses until the first page is loaded | 103 ms | 374 ms |
| Run-time compilation until the first page is loaded | 416 ms | 447 ms |
| Managed heap after the lists are loaded | 33 MB | 39 MB (0.3.0: 57 MB) |

### 1, 5 and 10 tabs

All tabs loaded, 20 s to settle, then a 30 s sample. Medians of three rounds.

| | 1 tab: 0.3.0 | 0.4.0 | 5 tabs: 0.3.0 | 0.4.0 | 10 tabs: 0.3.0 | 0.4.0 |
|---|---:|---:|---:|---:|---:|---:|
| Processes | 8 | 8 | 12 | 12 | 17 | 17 |
| **Private memory, all processes** | 364.0 MB | **337.0 MB** (−7%) | 665.2 MB | **655.0 MB** (−2%) | 1,083.5 MB | **1,050.1 MB** (−3%) |
| Working set, all processes | 602.5 MB | 567.7 MB (−6%) | 749.9 MB | 732.0 MB (−2%) | 1,014.1 MB | 972.6 MB (−4%) |
| Private working set, all processes | 223.9 MB | 192.3 MB (−14%) | 320.2 MB | 297.5 MB (−7%) | 473.6 MB | 436.9 MB (−8%) |
| **Armchro.exe private memory** | 112.2 MB | **77.9 MB** (−31%) | 100.3 MB | **75.0 MB** (−25%) | 111.3 MB | **76.1 MB** (−32%) |
| CPU at rest, all processes | 0.31% | 0.25% | 0.94% | 0.86% | 1.12% | 1.13% |
| CPU at rest, Armchro.exe | 0.130% | 0.052% | 0.156% | 0.013% | 0.052% | 0.000% |
| Time to open and load all tabs | 1,788 ms | 1,604 ms (−10%) | 4,363 ms | 4,727 ms (+8%) | 8,257 ms | 7,657 ms (−7%) |
| Script round trip in the page (median) | 1.5 ms | 1.4 ms | 1.4 ms | 1.3 ms | 1.3 ms | 1.4 ms |
| Frame round trip in the page (median) | 1.5 ms | 1.6 ms | 1.5 ms | 1.4 ms | 1.3 ms | 1.4 ms |
| Largest event-loop delay in the page | 13.2 ms | 13.9 ms | 10.9 ms | 13.0 ms | 21.6 ms | 11.2 ms |
| Tab switch until drawn (median / 95th percentile) | | | 29.0 / 38.1 ms | 32.6 / 45.6 ms | 33.4 / 46.4 ms | 32.7 / 45.1 ms |

Private memory by process (MB; each role is the median of its own three values, so the roles do not add up exactly
to the total):

| Process role | 1 tab: 0.3.0 | 0.4.0 | 5 tabs: 0.3.0 | 0.4.0 | 10 tabs: 0.3.0 | 0.4.0 |
|---|---:|---:|---:|---:|---:|---:|
| Armchro.exe (interface, filter engine) | 112.2 | 77.9 | 100.3 | 75.0 | 111.3 | 76.1 |
| Browser process | 46.0 | 45.8 | 66.4 | 67.2 | 93.3 | 92.1 |
| GPU process | 113.7 | 113.9 | 209.9 | 218.6 | 354.4 | 344.9 |
| Renderers | 65.9 (2) | 72.4 (2) | 261.5 (6) | 265.5 (6) | 495.1 (11) | 508.1 (11) |
| Network, storage and other utilities | 23.8 (2) | 23.8 (2) | 24.5 (2) | 24.5 (2) | 25.8 (2) | 25.7 (2) |
| Crash handler | 3.0 | 3.0 | 3.0 | 3.0 | 3.0 | 3.0 |

The whole saving is in Armchro.exe (25–35 MB). The engine's processes (browser, GPU, renderers, utilities) are
Chromium's and are the same in both versions within run-to-run variation: for example, the renderers of one tab
used 65–76 MB in 0.3.0 rounds and 64–77 MB in 0.4.0 rounds, counting the rounds of the rejected variant too.

### Two profiles (3 tabs each)

| | 0.3.0 | 0.4.0 | change |
|---|---:|---:|---:|
| One profile, 3 tabs: private memory, all processes | 519.0 MB | 472.9 MB | −9% |
| Two profiles, 3 tabs each | 786.0 MB | 733.7 MB | −7% |
| Added by the second profile | 266.6 MB | 260.8 MB | −2% |
| Engine processes added by the second profile | 4 | 4 | same |
| Armchro.exe private memory (two profiles) | 116.6 MB | 87.0 MB | −25% |

Each profile still gets its own engine profile and its own browser, GPU and utility processes; the saving is in
Armchro.exe.

### Sleeping and unloaded tabs (5 tabs, the 4 background tabs changed)

| | 0.3.0 | 0.4.0 | change |
|---|---:|---:|---:|
| Private memory, all awake | 675.6 MB | 648.5 MB | −4% |
| Private memory, asleep (`TrySuspendAsync`) | 677.4 MB | 654.2 MB | −3% |
| Working set, asleep | 649.8 MB | 616.9 MB | −5% |
| Private memory, unloaded | 388.7 MB | 456.3 MB | +17% (GPU process, see below) |
| Private memory, unloaded, without the GPU process | 271.7 MB | 240.2 MB | −12% |
| Private memory after the automatic policy | 410.1 MB | 377.1 MB | −8% |
| Waking a sleeping tab until drawn | 39 ms | 39 ms | same |
| Reloading an unloaded tab until drawn | 848 ms | 845 ms | same |
| Automatic policy after 16 / 130 minutes | 1 asleep, 3 unloaded / 4 unloaded | the same | |

The "unloaded" total depends on when Chromium's GPU process gives memory back. In every round of both versions it
was either about 113 MB or about 220 MB (0.3.0: 112, 115, 220 MB; 0.4.0: 223, 135, 220 MB), so the median total
picked a 220 MB round for 0.4.0 and a 115 MB round for 0.3.0. Without the GPU process, 0.4.0 used less in every
round (234–241 MB against 271–274 MB).

### CPU (% of all 4 logical CPUs unless noted)

| | 0.3.0 | 0.4.0 | change |
|---|---:|---:|---:|
| Idle, 1 tab: all processes | 0.77% | 0.66% | −15% |
| Idle, 1 tab: Armchro.exe | 0.156% | 0.046% | −71% |
| 10 page loads: all processes | 41.6% | 41.2% | −1% |
| 10 page loads: Armchro.exe | 12.6% | 11.3% | −10% |
| 10 page loads: Armchro.exe interface thread (% of one CPU) | 8.0% | 10.9% | +37% (see "Regressions") |
| 10 page loads: Armchro.exe other threads (% of one CPU) | 44.1% | 34.3% | −22% |
| Page load time (median / 95th percentile) | 205.5 / 626.5 ms | 205.8 / 629.2 ms | same |
| 200 MB download: all processes | 6.9% | 5.4% | −22% |
| 200 MB download: Armchro.exe | 4.4% | 3.3% | −26% |
| 40 tab switches: all processes | 12.4% | 7.8% | −37% |
| 40 tab switches: Armchro.exe | 6.5% | 2.0% | −69% |
| Tab switch until drawn (median) | 25.0 ms | 24.5 ms | same |
| Animated page, window visible: all processes | 6.6% | 6.3% | −4% |
| Animated page, window minimized: all processes | 0.16% | 0.10% | −38% |

### Low memory (Windows reports 92% in use; 8 tabs)

| | 0.3.0 | 0.4.0 | change |
|---|---:|---:|---:|
| Private memory before | 908.2 MB | 884.4 MB | −3% |
| Private memory after the low-memory policy | 385.0 MB | 356.0 MB | −8% |
| Freed | 523.2 MB | 523.0 MB | same |
| Policy checks needed | 7 | 7 | same |
| Tabs afterwards | 7 unloaded, the active tab live | the same | |

### Opening, loading and closing a tab 100 times

| | 0.3.0 | 0.4.0 |
|---|---:|---:|
| Engine processes (start / after 100 / after 30 s rest) | 8 / 8 / 8 | 8 / 8 / 8 |
| Armchro.exe private memory (start / after 100 / after rest) | 110.6 / 102.1 / 102.2 MB | 70.2 / 76.1 / 77.1 MB |
| All processes, private memory (start / after 100 / after rest) | 374.2 / 488.5 / 384.2 MB | 335.9 / 460.7 / 366.8 MB |
| Handles (start / after 100 / after rest) | 645 / 652 / 640 | 648 / 644 / 635 |
| GDI / USER objects after 100 | 23 / 40 | 23 / 41 |
| Open, load and close (median) | 479.3 ms | 477.0 ms |

No leak in either version: processes, handles and GDI/USER objects return to their starting values, and
Armchro.exe stays flat (0.4.0 settles at about 76 MB once the run-time compiler and caches have warmed up).

### 30 minutes idle (5 tabs, window open; one run each)

| | 0.3.0 | 0.4.0 | change |
|---|---:|---:|---:|
| Average CPU, all processes | 0.493% | 0.518% | +5% (see "Regressions") |
| Average CPU, Armchro.exe | 0.029% | 0.009% | −69% |
| Private memory, all processes, minute 1 / 15 / 30 | 656.1 / 643.5 / 647.1 MB | 621.6 / 623.1 / 624.3 MB | −5% / −3% / −4% |
| Armchro.exe, minute 1 / 15 / 30 | 106.2 / 101.7 / 103.8 MB | 68.4 / 68.2 / 68.2 MB | −36% / −33% / −34% |
| Tabs at the end | 4 asleep, the active tab live | the same | |

### 60-minute browsing session (the same seeded sequence; one run each)

| | 0.3.0 | 0.4.0 | change |
|---|---:|---:|---:|
| Actions / page loads | 346 / 151 | 346 / 151 | same |
| Page load (median / 95th percentile) | 615.3 / 631.6 ms | 615.2 / 632.3 ms | same |
| Tab switch until drawn (median / 95th percentile) | 45.7 / 109.3 ms | 46.4 / 102.6 ms | +2% / −6% |
| Average CPU, all processes | 0.99% | 0.92% | −7% |
| Average CPU, Armchro.exe | 0.16% | 0.12% | −25% |
| Private memory, all processes (average / highest sample) | 817 / 977 MB | 772 / 926 MB | −6% / −5% |
| Armchro.exe (first / last sample) | 108.5 / 106.7 MB | 68.0 / 76.0 MB | −37% / −29% |

### How much single runs vary

The three rounds of each version, in the order they ran. The medians above smooth out single slow runs such as the
12.9 s for 10 tabs in 0.3.0's first round or the 9.2 s for 5 tabs in 0.4.0's third round.

| Measurement | 0.3.0 rounds | 0.4.0 rounds |
|---|---|---|
| 1 tab: time to open and load | 1,788 / 1,820 / 1,766 ms | 1,698 / 1,564 / 1,604 ms |
| 5 tabs: time to open and load | 4,162 / 4,363 / 4,648 ms | 4,273 / 4,727 / 9,209 ms |
| 10 tabs: time to open and load | 12,894 / 8,257 / 7,742 ms | 7,657 / 7,903 / 7,624 ms |
| 10 tabs: private memory, all processes | 1,082 / 1,099 / 1,084 MB | 1,066 / 1,050 / 1,005 MB |
| 10 tabs: GPU process | 354 / 352 / 359 MB | 356 / 345 / 329 MB |
| 10 page loads: Armchro.exe CPU | 15.3 / 12.5 / 12.6% | 11.3 / 10.6 / 11.4% |
| 10 page loads: all processes CPU | 41.6 / 46.1 / 39.7% | 41.2 / 39.2 / 42.4% |
| 40 tab switches: Armchro.exe CPU | 6.47 / 6.53 / 6.44% | 2.15 / 2.01 / 1.95% |
| 200 MB download: Armchro.exe CPU | 4.39 / 3.65 / 4.93% | 3.26 / 3.43 / 3.22% |
| Idle, 1 tab: Armchro.exe CPU | 0.149 / 0.156 / 0.182% | 0.046 / 0.039 / 0.052% |
| Low memory: private memory after the policy | 384 / 385 / 391 MB | 355 / 356 / 361 MB |
| Open, load and close a tab (median) | 479.5 / 479.3 / 478.9 ms | 475.4 / 477.0 / 478.0 ms |
| Warm start: window visible (median of 5) | 1,453 / 1,500 / 1,412 ms | 1,342 / 1,251 / 1,251 ms |
| First start: first page loaded (median of 3) | 3,280 / 3,524 / 3,577 ms | 3,786 / 3,458 / 3,231 ms |

The differences in Armchro.exe's CPU and memory and in warm startup are larger than the spread: every 0.4.0 round is
better than every 0.3.0 round. The time to open 5 tabs and the first start's first page overlap between the
versions.

### Regressions and differences within noise

**Regressions:**

- **Window on a first start: 1,534 → 1,689 ms (+10%, 9 starts each).** In three later sessions with 12 first starts
  each, 0.4.0's median was 1,600, 1,637 and 1,573 ms (0.3.0 in another session that evening: 1,607 ms, 9 starts). It
  affects the first start of a new data folder and the first start after an Armchro update (the compiled cache then
  no longer matches); every other start uses the cache and is faster than 0.3.0.
  - Cause: without a usable cache, both versions parse the lists while the window is built. In 0.4.0 that also
    builds the compact stores and the cache data, so it takes longer (lists loaded at 2,624 instead of 2,332 ms).
    It allocated 333 MB before the window was shown, and the garbage collections cost 282 ms of pauses.
  - In 4 of 9 first starts, the interface thread also stood still for 500–600 ms during or right after showing the
    window (0.3.0: 1 of 9). These stalls disappeared when the parse ran at normal priority. That points to the
    collections being triggered by the below-normal parse thread, which then waits for the CPU while the interface
    thread waits for it.
  - Two fixes were measured and rejected (Phase 2, "Measured and rejected"). The first page of a first start is not
    later than in 0.3.0 (3,524 → 3,466 ms).
- **The interface thread used more CPU while pages loaded: 8.0% → 10.9% of one CPU.** That is about 7 ms more per
  page load. The rounds overlap (0.3.0: 6.1–9.8%, 0.4.0: 8.6–11.0%), so this may be partly noise. Armchro.exe as a
  whole used 10% less, page load times were the same, and Armchro's own handlers took 47 ms for 10 page loads (the
  baseline measurement: 48 ms). The rest of the interface thread's time is WPF and the WebView2 interop; the cause
  of the difference was not found.
- **30 minutes idle, all processes: 0.493% → 0.518% of all CPUs (+5%, one run each).** Armchro.exe itself went
  down (0.029% → 0.009%). The 0.025-point difference is in Chromium's processes, and it is smaller than the
  round-to-round variation of idle CPU: 0.44–0.83% for one idle tab in 0.3.0 rounds.
- **Disk:** the compiled cache adds about 19 MB.

**Differences within the run-to-run spread (not counted as regressions):**

- Opening 5 tabs: 4,363 → 4,727 ms (+8%). The rounds overlap (4,162–4,648 against 4,273–9,209 ms), and with 1 and
  10 tabs 0.4.0 was faster.
- Tab switch with 5 tabs, 95th percentile: 38.1 → 45.6 ms. Rounds: 37.8–44.9 against 38.8–49.5 ms; the median and
  the 10-tab values are the same or better.
- Largest event-loop delay in the page with 5 tabs: 10.9 → 13.0 ms. Rounds: 9.4–15.3 against 9.9–14.0 ms.
- Renderer memory: for example, 65–76 MB (0.3.0) against 64–77 MB (0.4.0) for one tab across all rounds.
- Unloaded tabs, all processes: the GPU process, explained above.

## Phase 4: regression tests

All tests were run on the final code (after the last change, writing the cache after the engine is in use). The
rejected startup variant (parsing after the window is shown) was put through the same checks before it was
measured and rejected: 239 / 239 unit tests, 41 / 41 end-to-end tests in 9 min 33 s, and the protection check, all
passed. The final code differs from the measured builds only in a comment.

| Check | Result |
|---|---|
| Unit tests (`tests/Armchro.Tests`) | **239 / 239 passed** (24 new: both compact rule stores against a straightforward reference implementation on randomized rules and requests, list order and rule text, the third-party check, the engine cache including damaged, truncated, empty and outdated files, and the list manager writing, using and replacing the cache) |
| End-to-end tests (`tests/Armchro.E2E`, real WebView2, test build of 0.4.0) | **41 / 41 passed** in 9 min 47 s, including the new `AddressEnteredWhileThePageIsCreated_IsOpened`, which fails on 0.3.0 |
| Ad-blocking engine, 72,000 requests with the four real lists | **0 differences** from 0.3.0 (blocked or not, category, list and rule text), both for a freshly built engine and for one loaded from the compiled cache |
| The four protection lists in the running app (see below) | **All sampled addresses blocked**, on the first start and on the next start (0.4.0: engine from the compiled cache); all navigations to listed malicious sites showed the warning page |
| Profile isolation | Passed: `ProfilesAndPrivateWindowsShareNothing`, `DeletingAProfileRemovesItsEngineData`, `IncompleteProfileDeletionIsReportedAndFinishedAtNextStart`, both deferred-cleanup tests and `SearchSuggestionsShareNoCookiesOrConnectionsBetweenProfiles`. The benchmark's two-profile scenario also showed 4 engine processes added by the second profile in both versions (one engine profile per Armchro profile, unchanged). |
| SmartScreen | Not changed by this work (no change to the engine environment, its options or the download code). `SmartScreenDecisionIsShownToTheUserAndNeverTakenForThem` and the five other download-security tests passed. |
| No unsaved data lost | Passed: `ClosingATabWithTypedTextAsksFirst`, `UnloadingFromTheMenuAsksFirst_AutomaticUnloadingNeverTouchesTypedText`, `ClosingTheWindowWithTypedTextAsksFirst`, `APageProcessCrash_AffectsOnlyThatPage_OtherTabsKeepTheirTypedText`, `AHungPageWithPossiblyTypedText_IsNeverClosedWithoutAsking` |
| Tab restoration | Passed: `RestoredTabsWaitForTheFullFilterLists` (no request before the full lists are active), `ABrowserProcessFailure_KeepsEveryTabAndWindow_AndBlockingAfterTheRestart`, `AProfileFrom020_SurvivesTheUpgrade_AndARollbackTo020`. In the startup benchmark every start with 5 restored tabs loaded the restored active tab. The automatic sleep and unload policy produced the same tab states as 0.3.0. |
| Background CPU | Armchro.exe: not increased. Over 30 idle minutes it averaged 0.009% of all CPUs (0.3.0: 0.029%), and with one idle tab 0.046% (0.3.0: 0.156%). All processes over 30 idle minutes: 0.518% against 0.493% in one run each, within the run-to-run variation (see "Regressions" in Phase 3). |
| Hardware acceleration for web pages | Unchanged (web content is drawn by Chromium's GPU process in both versions; only the drawing of Armchro's own interface was measured with the GPU and that idea rejected). |

### The four protection lists in the running app

`Armchro.Perf protection-check` (`tests/Armchro.Perf/ProtectionCheck.cs`) starts the real app (test build) with the
same snapshot of the four lists and takes random samples (fixed seed) of rules that name an address:

- EasyList and EasyPrivacy: 20 plain host rules each, requested as images.
- URLhaus and Phishing URL Blocklist: 20 listed hosts and 20 host+path rules each, requested as images; half of them
  were also opened as pages, which must show the dangerous-site warning page.

Every host name is resolved to a local test server (WebView2 `--host-resolver-rules`), so a request that is not
blocked reaches that server and nothing leaves the PC. Each version was checked on a first start (engine built from
the lists) and on the next start of the same data folder.

| | 0.3.0 first start | 0.3.0 next start | 0.4.0 first start | 0.4.0 next start (compiled cache) |
|---|---:|---:|---:|---:|
| EasyList: blocked | 20 / 20 | 20 / 20 | 20 / 20 | 20 / 20 |
| EasyPrivacy: blocked | 20 / 20 | 20 / 20 | 20 / 20 | 20 / 20 |
| URLhaus: blocked | 40 / 40 | 40 / 40 | 40 / 40 | 40 / 40 |
| URLhaus: warning page shown | 20 / 20 | 20 / 20 | 20 / 20 | 20 / 20 |
| Phishing: blocked | 40 / 40 | 40 / 40 | 40 / 40 | 40 / 40 |
| Phishing: warning page shown | 20 / 20 | 20 / 20 | 20 / 20 | 20 / 20 |
| Requests that reached the server | 0 | 0 | 0 | 0 |

The warning pages named the right list ("Malicious URL Blocklist (URLhaus)", "Phishing URL Blocklist"). As a control,
the same check on 0.4.0 **without** the four lists let every one of these requests through to the local server, so
the check does detect an address that is not blocked.

## Remaining bottlenecks

Measured, but not solved in 0.4.0:

- **Loading the main window's XAML still takes about 520 ms** (warm start: 495 → 1,019 ms after the process was
  created), the largest single phase before the window appears. The GC pauses that inflated it are gone, so what is
  left is WPF building the window itself.
- **The GPU process grows with the number of open tabs** (about 113, 220 and 334 MB for 1, 5 and 10 tabs), although
  only one tab is visible, and it releases that memory on its own schedule after tabs sleep or unload. In the
  low-memory scenario it kept about 106 MB after unloading 7 of 8 tabs in all six repeated rounds, but 297 MB in one
  earlier run; after unloading 4 of 5 tabs it kept either about 113 or about 220 MB. This is inside Chromium;
  WebView2 offers no API to make it release memory.
- **Renderers are Chromium's:** 35–50 MB per site process with the test pages. Sleeping tabs (`TrySuspendAsync`,
  plus `MemoryUsageTargetLevel.Low` for background tabs) stop timers and scripts and lower the working set, but free
  no private memory; only unloading a tab does.
- **Without a usable compiled cache, the lists are still parsed while the window is built.** This happens on the
  first start of a data folder and on the first start after an Armchro update. Parsing the 20 MB of list text takes
  about 0.7–1 s on a background thread, with about 360–400 MB of short-lived allocations and 250–450 ms of GC
  pauses. On those starts the window appears about 10% later than in 0.3.0 (see "Regressions"). Moving the parse
  (to normal priority, or to after the window is shown) only moved the cost elsewhere. The remaining fix is a
  parser that allocates much less. The background rebuild after a list update (every 4 days) parses too, but while
  Armchro is already running, and it writes a new cache for the next start.
- **Run-time compilation in the first minutes:** with `TieredPGO` off, hot methods are still compiled once more
  (optimized) in the background after startup.
- **The compiled cache takes about 19 MB of disk space** in addition to the 20 MB of list text.

Limits of these measurements:

- One PC (2 cores, 4 threads) and one WebView2 Runtime version (150). Faster or slower PCs will show different
  absolute numbers.
- "First start" means a new data folder, not a cold operating system: starting right after a reboot (nothing in the
  file cache) was not measured.
- The sites are synthetic and local. Real sites send many more third-party requests per page, so the faster request
  check should matter more there, but that was not measured.
- Single runs of the scenario suite vary noticeably (see Phase 3); that is why it was repeated.
