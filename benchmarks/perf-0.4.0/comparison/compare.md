Every value of the scenario suite is the median of 3 rounds (see tools\perf-merge.ps1).

### Startup (release builds; medians of 9 / 9 first starts, 15 / 15 warm starts, 9 / 9 starts with 5 restored tabs)

| | v030 | v040 | change |
|---|---:|---:|---:|
| Window visible, first start of a new profile | 1534 ms | 1689 ms | +10% |
| Window visible, warm start | 1429 ms | 1266 ms | -11% |
| Window visible, 5 restored tabs | 1639 ms | 1371 ms | -16% |
| First page loaded, first start | 3524 ms | 3466 ms | -2% |
| First page loaded, warm start | 2502 ms | 2335 ms | -7% |
| First page loaded, 5 restored tabs | 2517 ms | 2299 ms | -9% |
| Armchro.exe private memory 8 s after the first page (warm) | 111.9 MB | 65.4 MB | -42% |
| Armchro.exe private memory (5 restored tabs) | 111.6 MB | 66.5 MB | -40% |

Startup phases (warm start, median, ms after process start):

| Phase | v030 | v040 |
|---|---:|---:|
| .NET runtime and WPF ready (OnStartup) | 223 | 223 |
| WebView2 runtime checked | 291 | 296 |
| app services created | 345 | 352 |
| profile opened | 520 | 480 |
| window: constructor entered | 543 | 501 |
| window: XAML loaded | 1145 | 1020 |
| window: first layout pass done | 1343 | 1182 |
| window: native window created | 1389 | 1225 |
| main window shown | 1450 | 1278 |
| full filter lists loaded | 1554 | 1386 |
| first web view created | 1715 | 1561 |
| first page loaded | 2502 | 2335 |

### 1 tab(s), all loaded, 20 s settle, 30 s sample

| | v030 | v040 | change |
|---|---:|---:|---:|
| Processes | 8 | 8 | 0% |
| Private memory, all processes | 364 MB | 337 MB | -7% |
| Working set, all processes | 602.5 MB | 567.7 MB | -6% |
| Private working set, all processes | 223.9 MB | 192.3 MB | -14% |
| Armchro.exe private memory | 112.2 MB | 77.9 MB | -31% |
| CPU, all processes (% of all CPUs) | 0.312% | 0.247% | -21% |
| CPU, Armchro.exe | 0.13% | 0.052% | -60% |
| Time to open and load all tabs | 1788 ms | 1604 ms | -10% |
| Script round trip (median) | 1.5 ms | 1.4 ms | -7% |
| Frame round trip (median) | 1.5 ms | 1.6 ms | +7% |
| Largest event-loop delay in the page | 13.2 ms | 13.9 ms | +5% |

Private memory by process role (v030 -> v040, MB):

| Role | Count | v030 | v040 |
|---|---:|---:|---:|
| ui | 1 / 1 | 112.2 | 77.9 |
| browser | 1 / 1 | 46 | 45.8 |
| gpu | 1 / 1 | 113.7 | 113.9 |
| renderer | 2 / 2 | 65.9 | 72.4 |
| utility | 2 / 2 | 23.8 | 23.8 |
| crashpad | 1 / 1 | 3 | 3 |

### 5 tab(s), all loaded, 20 s settle, 30 s sample

| | v030 | v040 | change |
|---|---:|---:|---:|
| Processes | 12 | 12 | 0% |
| Private memory, all processes | 665.2 MB | 655 MB | -2% |
| Working set, all processes | 749.9 MB | 732 MB | -2% |
| Private working set, all processes | 320.2 MB | 297.5 MB | -7% |
| Armchro.exe private memory | 100.3 MB | 75 MB | -25% |
| CPU, all processes (% of all CPUs) | 0.935% | 0.857% | -8% |
| CPU, Armchro.exe | 0.156% | 0.013% | -92% |
| Time to open and load all tabs | 4363 ms | 4727 ms | +8% |
| Script round trip (median) | 1.4 ms | 1.3 ms | -7% |
| Frame round trip (median) | 1.5 ms | 1.4 ms | -7% |
| Largest event-loop delay in the page | 10.9 ms | 13 ms | +19% |
| Tab switch until drawn (median) | 29 ms | 32.6 ms | +12% |
| Tab switch until drawn (95th percentile) | 38.1 ms | 45.6 ms | +20% |

Private memory by process role (v030 -> v040, MB):

| Role | Count | v030 | v040 |
|---|---:|---:|---:|
| ui | 1 / 1 | 100.3 | 75 |
| browser | 1 / 1 | 66.4 | 67.2 |
| gpu | 1 / 1 | 209.9 | 218.6 |
| renderer | 6 / 6 | 261.5 | 265.5 |
| utility | 2 / 2 | 24.5 | 24.5 |
| crashpad | 1 / 1 | 3 | 3 |

### 10 tab(s), all loaded, 20 s settle, 30 s sample

| | v030 | v040 | change |
|---|---:|---:|---:|
| Processes | 17 | 17 | 0% |
| Private memory, all processes | 1083.5 MB | 1050.1 MB | -3% |
| Working set, all processes | 1014.1 MB | 972.6 MB | -4% |
| Private working set, all processes | 473.6 MB | 436.9 MB | -8% |
| Armchro.exe private memory | 111.3 MB | 76.1 MB | -32% |
| CPU, all processes (% of all CPUs) | 1.116% | 1.129% | +1% |
| CPU, Armchro.exe | 0.052% | 0% | -100% |
| Time to open and load all tabs | 8257 ms | 7657 ms | -7% |
| Script round trip (median) | 1.3 ms | 1.4 ms | +8% |
| Frame round trip (median) | 1.3 ms | 1.4 ms | +8% |
| Largest event-loop delay in the page | 21.6 ms | 11.2 ms | -48% |
| Tab switch until drawn (median) | 33.4 ms | 32.7 ms | -2% |
| Tab switch until drawn (95th percentile) | 46.4 ms | 45.1 ms | -3% |

Private memory by process role (v030 -> v040, MB):

| Role | Count | v030 | v040 |
|---|---:|---:|---:|
| ui | 1 / 1 | 111.3 | 76.1 |
| browser | 1 / 1 | 93.3 | 92.1 |
| gpu | 1 / 1 | 354.4 | 344.9 |
| renderer | 11 / 11 | 495.1 | 508.1 |
| utility | 2 / 2 | 25.8 | 25.7 |
| crashpad | 1 / 1 | 3 | 3 |

### Two profiles (3 tabs each)

| | v030 | v040 | change |
|---|---:|---:|---:|
| One profile, 3 tabs: private memory | 519 MB | 472.9 MB | -9% |
| Two profiles, 3 tabs each: private memory | 786 MB | 733.7 MB | -7% |
| Added by the second profile | 266.6 MB | 260.8 MB | -2% |
| Processes added by the second profile | 4 | 4 | 0% |
| Armchro.exe private memory (two profiles) | 116.6 MB | 87 MB | -25% |

### Sleeping and unloaded tabs (5 tabs, the 4 background tabs changed)

| | v030 | v040 | change |
|---|---:|---:|---:|
| Private memory: awake | 675.6 MB | 648.5 MB | -4% |
| Working set: awake | 756.8 MB | 720.2 MB | -5% |
| Private memory: asleep | 677.4 MB | 654.2 MB | -3% |
| Working set: asleep | 649.8 MB | 616.9 MB | -5% |
| Private memory: unloaded | 388.7 MB | 456.3 MB | +17% |
| Working set: unloaded | 603.4 MB | 596.9 MB | -1% |
| Private memory: afterPolicy | 410.1 MB | 377.1 MB | -8% |
| Working set: afterPolicy | 592.1 MB | 552.4 MB | -7% |
| Waking a sleeping tab until drawn | 39 ms | 39 ms | 0% |
| Reloading an unloaded tab until drawn | 848 ms | 845 ms | 0% |
| Automatic policy (+16 min / +130 min) | Sleeping,Unloaded,Unloaded,Unloaded,Live / Unloaded,Unloaded,Unloaded,Unloaded,Live | Sleeping,Unloaded,Unloaded,Unloaded,Live / Unloaded,Unloaded,Unloaded,Unloaded,Live | |

### CPU (% of all 4 logical CPUs unless noted)

| | v030 | v040 | change |
|---|---:|---:|---:|
| Idle, 1 tab: all processes | 0.774% | 0.657% | -15% |
| Idle, 1 tab: Armchro.exe | 0.156% | 0.046% | -71% |
| Browsing (10 page loads): all processes | 41.574% | 41.153% | -1% |
| Browsing: Armchro.exe | 12.568% | 11.321% | -10% |
| Browsing: Armchro.exe interface thread (% of one CPU) | 7.98% | 10.94% | +37% |
| Browsing: Armchro.exe other threads (% of one CPU) | 44.14% | 34.27% | -22% |
| Browsing: page load (median) | 205.5 ms | 205.8 ms | 0% |
| Browsing: page load (95th percentile) | 626.5 ms | 629.2 ms | 0% |
| 200 MB download: all processes | 6.861% | 5.379% | -22% |
| 200 MB download: Armchro.exe | 4.391% | 3.259% | -26% |
| Tab switching (40 switches): all processes | 12.44% | 7.789% | -37% |
| Tab switching: Armchro.exe | 6.472% | 2.007% | -69% |
| Tab switching: median until drawn | 25 ms | 24.5 ms | -2% |
| Animated page, window visible | 6.551% | 6.259% | -4% |
| Animated page, window minimized | 0.156% | 0.097% | -38% |

### Low memory (Windows reports 92% in use; 8 tabs)

| | v030 | v040 | change |
|---|---:|---:|---:|
| Private memory before | 908.2 MB | 884.4 MB | -3% |
| Private memory after the policy | 385 MB | 356 MB | -8% |
| Freed | 523.2 MB | 523 MB | 0% |
| Policy checks needed | 7 | 7 | 0% |
| Tabs afterwards | Unloaded,Unloaded,Unloaded,Unloaded,Unloaded,Unloaded,Unloaded,Live | Unloaded,Unloaded,Unloaded,Unloaded,Unloaded,Unloaded,Unloaded,Live | |

### Opening, loading and closing a tab 100 times

| Point | v030 processes / private MB / Armchro.exe MB / handles / GDI / USER | v040 processes / private MB / Armchro.exe MB / handles / GDI / USER |
|---|---|---|
| after 0 | 8 / 374.2 / 110.6 / 645 / 23 / 37 | 8 / 335.9 / 70.2 / 648 / 23 / 38 |
| after 20 | 8 / 486.6 / 108.6 / 656 / 23 / 41 | 8 / 467.8 / 75.4 / 654 / 23 / 40 |
| after 40 | 8 / 507.5 / 110.5 / 651 / 23 / 41 | 8 / 478.9 / 76.8 / 645 / 23 / 41 |
| after 60 | 8 / 495 / 109.8 / 655 / 23 / 41 | 8 / 469.6 / 76.3 / 645 / 23 / 41 |
| after 80 | 8 / 495.3 / 103.4 / 654 / 23 / 42 | 8 / 462.3 / 75.9 / 649 / 23 / 41 |
| after 100 | 8 / 488.5 / 102.1 / 652 / 23 / 40 | 8 / 460.7 / 76.1 / 644 / 23 / 41 |
| after 30 s rest | 8 / 384.2 / 102.2 / 640 / 23 / 35 | 8 / 366.8 / 77.1 / 635 / 23 / 35 |

| Open, load and close (median) | 479.3 ms | 477 ms | 0% |

### 30 minutes idle (5 tabs, window open)

| | v030 | v040 | change |
|---|---:|---:|---:|
| Average CPU, all processes | 0.493% | 0.518% | +5% |
| Average CPU, Armchro.exe | 0.029% | 0.009% | -69% |
| Private memory at minute 1 | 656.1 MB | 621.6 MB | -5% |
| Armchro.exe private memory at minute 1 | 106.2 MB | 68.4 MB | -36% |
| Private memory at minute 15 | 643.5 MB | 623.1 MB | -3% |
| Armchro.exe private memory at minute 15 | 101.7 MB | 68.2 MB | -33% |
| Private memory at minute 30 | 647.1 MB | 624.3 MB | -4% |
| Armchro.exe private memory at minute 30 | 103.8 MB | 68.2 MB | -34% |
| Tab states at the end | S,S,S,S,L | S,S,S,S,L | |

### 60-minute browsing session (same seeded sequence)

| | v030 | v040 | change |
|---|---:|---:|---:|
| Actions | 346 | 346 | 0% |
| Page loads | 151 | 151 | 0% |
| Page load (median) | 615.3 ms | 615.2 ms | 0% |
| Page load (95th percentile) | 631.6 ms | 632.3 ms | 0% |
| Tab switch until drawn (median) | 45.7 ms | 46.4 ms | +2% |
| Tab switch until drawn (95th percentile) | 109.3 ms | 102.6 ms | -6% |
| Average CPU, all processes | 0.99% | 0.92% | -7% |
| Average CPU, Armchro.exe | 0.16% | 0.12% | -25% |
| Private memory, average of samples | 817 MB | 772 MB | -6% |
| Private memory, highest sample | 977 MB | 926 MB | -5% |
| Armchro.exe private memory, first sample | 108.5 MB | 68 MB | -37% |
| Armchro.exe private memory, last sample | 106.7 MB | 76 MB | -29% |

