Every value of the scenario suite is the median of 3 rounds (see tools\perf-merge.ps1).

### Startup (release builds; medians of 9 / 9 first starts, 15 / 15 warm starts, 9 / 9 starts with 5 restored tabs)

| | v040 | v041 | change |
|---|---:|---:|---:|
| Window visible, first start of a new profile | 1579 ms | 1304 ms | -17% |
| Window visible, warm start | 1289 ms | 1286 ms | 0% |
| Window visible, 5 restored tabs | 1404 ms | 1292 ms | -8% |
| First page loaded, first start | 3505 ms | 3379 ms | -4% |
| First page loaded, warm start | 2285 ms | 2248 ms | -2% |
| First page loaded, 5 restored tabs | 2273 ms | 2209 ms | -3% |
| Armchro.exe private memory 8 s after the first page (warm) | 65.7 MB | 65.3 MB | -1% |
| Armchro.exe private memory (5 restored tabs) | 65.8 MB | 65 MB | -1% |
| Window visible, first start after an update (9 / 9 starts) | 1580 ms | 1188 ms | -25% |
| First page loaded, first start after an update | 3161 ms | 2252 ms | -29% |

Runtime counters, cold starts (median; 0.3.0 logs none of the GC and allocation counters):

| Counter | v040 | v041 |
|---|---:|---:|
| GC pauses until main window shown (ms) | 252 | 73 |
| allocated until main window shown (MB) | 244 | 93 |
| GC pauses until first page loaded (ms) | 382 | 126 |
| allocated until first page loaded (MB) | 396 | 107 |
| full filter lists loaded | 2701 | 2114 |
| main window first rendered | 2027 | 1434 |

Runtime counters, update starts (median; 0.3.0 logs none of the GC and allocation counters):

| Counter | v040 | v041 |
|---|---:|---:|
| GC pauses until main window shown (ms) | 252 | 62 |
| allocated until main window shown (MB) | 263 | 93 |
| GC pauses until first page loaded (ms) | 369 | 116 |
| allocated until first page loaded (MB) | 414 | 107 |
| full filter lists loaded | 2604 | 1647 |
| main window first rendered | 2039 | 1263 |

Runtime counters, warm starts (median; 0.3.0 logs none of the GC and allocation counters):

| Counter | v040 | v041 |
|---|---:|---:|
| GC pauses until main window shown (ms) | 68 | 98 |
| allocated until main window shown (MB) | 90 | 54 |
| GC pauses until first page loaded (ms) | 104 | 136 |
| allocated until first page loaded (MB) | 91 | 55 |
| full filter lists loaded | 1386 | 1321 |
| main window first rendered | 1368 | 1304 |

Startup phases (warm start, median, ms after process start):

| Phase | v040 | v041 |
|---|---:|---:|
| .NET runtime and WPF ready (OnStartup) | 230 | 235 |
| WebView2 runtime checked | 304 | 274 |
| app services created | 357 | 297 |
| profile opened | 476 | 366 |
| window: constructor entered | 497 | 382 |
| window: XAML loaded | 1019 | 936 |
| window: first layout pass done | 1186 | 1111 |
| window: native window created | 1229 | 1157 |
| main window shown | 1282 | 1209 |
| full filter lists loaded | 1386 | 1321 |
| first web view created | 1509 | 1437 |
| first page loaded | 2285 | 2248 |

### 1 tab(s), all loaded, 20 s settle, 30 s sample

| | v040 | v041 | change |
|---|---:|---:|---:|
| Processes | 8 | 8 | 0% |
| Private memory, all processes | 335.5 MB | 327.7 MB | -2% |
| Working set, all processes | 563.2 MB | 555.4 MB | -1% |
| Private working set, all processes | 192.4 MB | 185 MB | -4% |
| Armchro.exe private memory | 77.1 MB | 71.5 MB | -7% |
| CPU, all processes (% of all CPUs) | 0.221% | 0.195% | -12% |
| CPU, Armchro.exe | 0.039% | 0.052% | +33% |
| Time to open and load all tabs | 1520 ms | 1984 ms | +31% |
| Script round trip (median) | 1.3 ms | 1.2 ms | -8% |
| Frame round trip (median) | 1.3 ms | 1.3 ms | 0% |
| Largest event-loop delay in the page | 14.2 ms | 14.2 ms | 0% |

Private memory by process role (v040 -> v041, MB):

| Role | Count | v040 | v041 |
|---|---:|---:|---:|
| ui | 1 / 1 | 77.1 | 71.5 |
| browser | 1 / 1 | 46.8 | 46.4 |
| gpu | 1 / 1 | 113.4 | 113.8 |
| renderer | 2 / 2 | 71.3 | 71 |
| utility | 2 / 2 | 23.8 | 23.8 |
| crashpad | 1 / 1 | 3.1 | 3 |

### 5 tab(s), all loaded, 20 s settle, 30 s sample

| | v040 | v041 | change |
|---|---:|---:|---:|
| Processes | 12 | 12 | 0% |
| Private memory, all processes | 651.8 MB | 649.1 MB | 0% |
| Working set, all processes | 721.1 MB | 717.9 MB | 0% |
| Private working set, all processes | 297.2 MB | 291.2 MB | -2% |
| Armchro.exe private memory | 75.3 MB | 75.2 MB | 0% |
| CPU, all processes (% of all CPUs) | 0.61% | 0.467% | -23% |
| CPU, Armchro.exe | 0% | 0% |  |
| Time to open and load all tabs | 4719 ms | 4836 ms | +2% |
| Script round trip (median) | 1.2 ms | 1.2 ms | 0% |
| Frame round trip (median) | 1.2 ms | 1.3 ms | +8% |
| Largest event-loop delay in the page | 9.4 ms | 24.3 ms | +159% |
| Tab switch until drawn (median) | 44.3 ms | 48.8 ms | +10% |
| Tab switch until drawn (95th percentile) | 56.8 ms | 53.6 ms | -6% |

Private memory by process role (v040 -> v041, MB):

| Role | Count | v040 | v041 |
|---|---:|---:|---:|
| ui | 1 / 1 | 75.3 | 75.2 |
| browser | 1 / 1 | 66.4 | 66.5 |
| gpu | 1 / 1 | 220.2 | 220.9 |
| renderer | 6 / 6 | 263.9 | 262.6 |
| utility | 2 / 2 | 24.7 | 24.6 |
| crashpad | 1 / 1 | 3.1 | 3 |

### 10 tab(s), all loaded, 20 s settle, 30 s sample

| | v040 | v041 | change |
|---|---:|---:|---:|
| Processes | 17 | 17 | 0% |
| Private memory, all processes | 1051.3 MB | 1050.9 MB | 0% |
| Working set, all processes | 963 MB | 964.1 MB | 0% |
| Private working set, all processes | 435.7 MB | 435.5 MB | 0% |
| Armchro.exe private memory | 74 MB | 73.7 MB | 0% |
| CPU, all processes (% of all CPUs) | 0.61% | 0.61% | 0% |
| CPU, Armchro.exe | 0% | 0% |  |
| Time to open and load all tabs | 8325 ms | 8410 ms | +1% |
| Script round trip (median) | 1.2 ms | 1.2 ms | 0% |
| Frame round trip (median) | 1.4 ms | 1.3 ms | -7% |
| Largest event-loop delay in the page | 9.8 ms | 14.8 ms | +51% |
| Tab switch until drawn (median) | 40 ms | 44.5 ms | +11% |
| Tab switch until drawn (95th percentile) | 54.9 ms | 57.2 ms | +4% |

Private memory by process role (v040 -> v041, MB):

| Role | Count | v040 | v041 |
|---|---:|---:|---:|
| ui | 1 / 1 | 74 | 73.7 |
| browser | 1 / 1 | 93 | 93.2 |
| gpu | 1 / 1 | 355.4 | 354.5 |
| renderer | 11 / 11 | 500.9 | 491.1 |
| utility | 2 / 2 | 25.8 | 25.9 |
| crashpad | 1 / 1 | 3 | 3 |

### Two profiles (3 tabs each)

| | v040 | v041 | change |
|---|---:|---:|---:|
| One profile, 3 tabs: private memory | 475.6 MB | 493 MB | +4% |
| Two profiles, 3 tabs each: private memory | 737.7 MB | 750.4 MB | +2% |
| Added by the second profile | 259.7 MB | 262.4 MB | +1% |
| Processes added by the second profile | 4 | 4 | 0% |
| Armchro.exe private memory (two profiles) | 86.1 MB | 81.5 MB | -5% |

### Sleeping and unloaded tabs (5 tabs, the 4 background tabs changed)

| | v040 | v041 | change |
|---|---:|---:|---:|
| Private memory: awake | 645.1 MB | 631.2 MB | -2% |
| Working set: awake | 719.9 MB | 714.2 MB | -1% |
| Private memory: asleep | 645.5 MB | 637.3 MB | -1% |
| Working set: asleep | 610.9 MB | 606.6 MB | -1% |
| Private memory: unloaded | 349.2 MB | 397.2 MB | +14% |
| Working set: unloaded | 560.8 MB | 557.5 MB | -1% |
| Private memory: afterPolicy | 380.9 MB | 377.6 MB | -1% |
| Working set: afterPolicy | 553.5 MB | 552.3 MB | 0% |
| Waking a sleeping tab until drawn | 44 ms | 57 ms | +30% |
| Reloading an unloaded tab until drawn | 691 ms | 837 ms | +21% |
| Automatic policy (+16 min / +130 min) | Sleeping,Unloaded,Unloaded,Unloaded,Live / Unloaded,Unloaded,Unloaded,Unloaded,Live | Sleeping,Unloaded,Unloaded,Unloaded,Live / Unloaded,Unloaded,Unloaded,Unloaded,Live | |

### CPU (% of all 4 logical CPUs unless noted)

| | v040 | v041 | change |
|---|---:|---:|---:|
| Idle, 1 tab: all processes | 0.474% | 0.267% | -44% |
| Idle, 1 tab: Armchro.exe | 0.065% | 0.065% | 0% |
| Browsing (10 page loads): all processes | 41.331% | 37.91% | -8% |
| Browsing: Armchro.exe | 12.73% | 10.191% | -20% |
| Browsing: Armchro.exe interface thread (% of one CPU) | 10.45% | 7.19% | -31% |
| Browsing: Armchro.exe other threads (% of one CPU) | 34.97% | 33.57% | -4% |
| Browsing: page load (median) | 203.5 ms | 204.7 ms | +1% |
| Browsing: page load (95th percentile) | 620.8 ms | 622.7 ms | 0% |
| 200 MB download: all processes | 3.749% | 3.924% | +5% |
| 200 MB download: Armchro.exe | 3.057% | 3.122% | +2% |
| Tab switching (40 switches): all processes | 8.76% | 8.871% | +1% |
| Tab switching: Armchro.exe | 2.249% | 2.377% | +6% |
| Tab switching: median until drawn | 29 ms | 29.3 ms | +1% |
| Animated page, window visible | 6.819% | 6.452% | -5% |
| Animated page, window minimized | 0.097% | 0.078% | -20% |

### Low memory (Windows reports 92% in use; 8 tabs)

| | v040 | v041 | change |
|---|---:|---:|---:|
| Private memory before | 885.2 MB | 891.4 MB | +1% |
| Private memory after the policy | 368.8 MB | 362.8 MB | -2% |
| Freed | 524.9 MB | 530.7 MB | +1% |
| Policy checks needed | 7 | 7 | 0% |
| Tabs afterwards | Unloaded,Unloaded,Unloaded,Unloaded,Unloaded,Unloaded,Unloaded,Live | Unloaded,Unloaded,Unloaded,Unloaded,Unloaded,Unloaded,Unloaded,Live | |

### Opening, loading and closing a tab 100 times

| Point | v040 processes / private MB / Armchro.exe MB / handles / GDI / USER | v041 processes / private MB / Armchro.exe MB / handles / GDI / USER |
|---|---|---|
| after 0 | 8 / 340.9 / 78.3 / 669 / 23 / 39 | 8 / 333.8 / 71.3 / 664 / 23 / 40 |
| after 20 | 8 / 459.2 / 80.5 / 663 / 23 / 42 | 8 / 456.7 / 73.3 / 670 / 23 / 43 |
| after 40 | 8 / 479.5 / 85.8 / 666 / 23 / 43 | 8 / 471 / 77.1 / 662 / 23 / 42 |
| after 60 | 8 / 474.4 / 82.9 / 666 / 23 / 43 | 8 / 464.3 / 77.3 / 662 / 23 / 42 |
| after 80 | 8 / 473.5 / 83.3 / 664 / 23 / 43 | 8 / 463.1 / 77.4 / 662 / 23 / 42 |
| after 100 | 8 / 469.6 / 83.7 / 665 / 23 / 43 | 8 / 459 / 77.4 / 660 / 23 / 43 |
| after 30 s rest | 8 / 374.3 / 84.1 / 653 / 23 / 37 | 8 / 366 / 77.6 / 649 / 23 / 37 |

| Open, load and close (median) | 482 ms | 481.6 ms | 0% |

