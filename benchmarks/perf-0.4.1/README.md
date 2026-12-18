# Benchmark results: 0.4.0 versus 0.4.1

Raw results behind [docs/PERFORMANCE_0.4.1.md](../../docs/PERFORMANCE_0.4.1.md). The Windows app benchmark (three
alternating rounds) and the 3 GB sandbox run are still to be run (`tools\perf\run-041-night.ps1`); add their merged
results here as `comparison/` and `rounds/` like `benchmarks/perf-0.4.0`.

| Folder | Contents |
|---|---|
| `engine-windows` | `parse-profile` of both engines on the development PC (two alternating runs each: v040, v041, v040b, v041b) |
| `engine-linux-server` | The same on an older Linux machine (i5-2410M, 2 threads, 1.5 GB), and the SHA-256 of both engines' dumps |
| `engine-dump-hashes` | SHA-256 of the `engine-dump` output on Windows: identical for 0.4.0 and 0.4.1, fresh and from the cache |
| `phone` | Redmi 13 (Android 16): released 0.4.0 APK against the 0.4.1 test APK, two cycles (2026-12-18), plus the partial first attempt |
| `ui-thread` | Interface-thread CPU during 10 page loads, 8 repetitions x 2 sessions: v030, v040, v040 with TieredPGO on |
| `window-prewarm` | Main-window XAML phase with nothing / the hidden parts' control types / the icon paid first; first versus later windows |
| `protection` | The four protection lists in the running 0.4.1 test build, first start and next start |
