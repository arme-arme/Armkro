# Benchmark results: 0.3.0 versus 0.4.0 (Windows)

Raw results behind [docs/PERFORMANCE_0.4.0.md](../../docs/PERFORMANCE_0.4.0.md), measured on 2026-12-04 on one PC
(Intel Core i7-7500U, 2 cores and 4 threads, 11.9 GB RAM, Windows 10 Pro 22H2, WebView2 Runtime 150) with
`tests/Armchro.Perf`. `v030` is 0.3.0 and `v040` is the final 0.4.0 code.

| Folder | Contents |
|---|---|
| `rounds/r1`, `r2`, `r3` | Startup (release builds) and the scenario suite (test builds) for both versions. Order: r1 0.4.0 then 0.3.0, r2 0.3.0 then 0.4.0, r3 0.4.0 then 0.3.0. |
| `comparison` | The three rounds merged with `tools\perf-merge.ps1` (median of every value; startup: all launches together), `spread.md` (each round's value), and `compare.md` from `tools\perf-compare.ps1`. The 30-minute idle and 60-minute browsing files (`*-idle.json`, `*-browse.json`) are single runs per version, with a 0.4.0 build from just before the last change (the compiled cache is now written after the new engine is in use; this affects only the first seconds of a first start). |
| `protection` | The four protection lists checked in the running app (`protection-check`): both versions, first start and next start, plus the negative control without the lists (`v040-protection-control.json`). |
| `rejected-startup-variants` | First-start experiments that were measured and not kept. `priority-ab` compares the current build (`below`) with list parsing at normal priority (`normal`). `defer-ab` compares it (`current`) with parsing after the window is shown (`defer`). `defer3` compares the current build with parsing after the window at below-normal (`deferlow`) and at normal priority (`defernormal`). Each has three alternating blocks of 4 first starts and 1–2 warm starts per variant. `defer-normal-vs-0.3.0` holds that variant against 0.3.0 in three alternating rounds (startup and the 1, 5 and 10 tab scenario) and its protection check. |

To render the tables again:

```powershell
powershell -ExecutionPolicy Bypass -File tools\perf-compare.ps1 -Results benchmarks\perf-0.4.0\comparison -A v030 -B v040
```
