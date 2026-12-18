Every value of the scenario suite is the median of 3 rounds (see tools\perf-merge.ps1).

### Startup (release builds; medians of 9 / 9 first starts, 15 / 15 warm starts, 9 / 9 starts with 5 restored tabs)

| | v030 | v040 | change |
|---|---:|---:|---:|
| Window visible, first start of a new profile | 1607 ms | 1280 ms | -20% |
| Window visible, warm start | 1448 ms | 1251 ms | -14% |
| Window visible, 5 restored tabs | 1591 ms | 1396 ms | -12% |
| First page loaded, first start | 3551 ms | 3704 ms | +4% |
| First page loaded, warm start | 2554 ms | 2332 ms | -9% |
| First page loaded, 5 restored tabs | 2538 ms | 2334 ms | -8% |
| Armchro.exe private memory 8 s after the first page (warm) | 112.1 MB | 65.7 MB | -41% |
| Armchro.exe private memory (5 restored tabs) | 112.6 MB | 66.6 MB | -41% |

Startup phases (warm start, median, ms after process start):

| Phase | v030 | v040 |
|---|---:|---:|
| .NET runtime and WPF ready (OnStartup) | 223 | 223 |
| WebView2 runtime checked | 291 | 293 |
| app services created | 346 | 349 |
| profile opened | 516 | 474 |
| window: constructor entered | 551 | 496 |
| window: XAML loaded | 1166 | 1013 |
| window: first layout pass done | 1352 | 1165 |
| window: native window created | 1408 | 1211 |
| main window shown | 1472 | 1260 |
| full filter lists loaded | 1632 | 1376 |
| first web view created | 1750 | 1545 |
| first page loaded | 2554 | 2332 |

### 1 tab(s), all loaded, 20 s settle, 30 s sample

| | v030 | v040 | change |
|---|---:|---:|---:|
| Processes | 8 | 8 | 0% |
| Private memory, all processes | 371.5 MB | 357.7 MB | -4% |
| Working set, all processes | 606.3 MB | 589.3 MB | -3% |
| Private working set, all processes | 227.4 MB | 211.3 MB | -7% |
| Armchro.exe private memory | 112.1 MB | 93.1 MB | -17% |
| CPU, all processes (% of all CPUs) | 0.355% | 0.195% | -45% |
| CPU, Armchro.exe | 0.165% | 0.052% | -68% |
| Time to open and load all tabs | 1837 ms | 2352 ms | +28% |
| Script round trip (median) | 1.4 ms | 1.4 ms | 0% |
| Frame round trip (median) | 1.5 ms | 1.5 ms | 0% |
| Largest event-loop delay in the page | 12.6 ms | 14 ms | +11% |

Private memory by process role (v030 -> v040, MB):

| Role | Count | v030 | v040 |
|---|---:|---:|---:|
| ui | 1 / 1 | 112.1 | 93.1 |
| browser | 1 / 1 | 46.8 | 46.1 |
| gpu | 1 / 1 | 113.7 | 114.1 |
| renderer | 2 / 2 | 72.2 | 76.6 |
| utility | 2 / 2 | 23.7 | 23.6 |
| crashpad | 1 / 1 | 3 | 3 |

### 5 tab(s), all loaded, 20 s settle, 30 s sample

| | v030 | v040 | change |
|---|---:|---:|---:|
| Processes | 12 | 12 | 0% |
| Private memory, all processes | 657.6 MB | 653.4 MB | -1% |
| Working set, all processes | 750.8 MB | 726.5 MB | -3% |
| Private working set, all processes | 321.3 MB | 293.3 MB | -9% |
| Armchro.exe private memory | 103.8 MB | 79 MB | -24% |
| CPU, all processes (% of all CPUs) | 0.805% | 0.909% | +13% |
| CPU, Armchro.exe | 0.117% | 0.013% | -89% |
| Time to open and load all tabs | 4337 ms | 5161 ms | +19% |
| Script round trip (median) | 1.4 ms | 1.3 ms | -7% |
| Frame round trip (median) | 1.4 ms | 1.4 ms | 0% |
| Largest event-loop delay in the page | 11.1 ms | 11.8 ms | +6% |
| Tab switch until drawn (median) | 32.8 ms | 33 ms | +1% |
| Tab switch until drawn (95th percentile) | 37.8 ms | 45.8 ms | +21% |

Private memory by process role (v030 -> v040, MB):

| Role | Count | v030 | v040 |
|---|---:|---:|---:|
| ui | 1 / 1 | 103.8 | 79 |
| browser | 1 / 1 | 66.8 | 66.4 |
| gpu | 1 / 1 | 210.6 | 219.5 |
| renderer | 6 / 6 | 249.1 | 260.1 |
| utility | 2 / 2 | 24.6 | 24.6 |
| crashpad | 1 / 1 | 3 | 3 |

### 10 tab(s), all loaded, 20 s settle, 30 s sample

| | v030 | v040 | change |
|---|---:|---:|---:|
| Processes | 17 | 17 | 0% |
| Private memory, all processes | 1071.4 MB | 1043 MB | -3% |
| Working set, all processes | 1013.8 MB | 973 MB | -4% |
| Private working set, all processes | 473.9 MB | 440.7 MB | -7% |
| Armchro.exe private memory | 110.2 MB | 77.3 MB | -30% |
| CPU, all processes (% of all CPUs) | 1.271% | 1.038% | -18% |
| CPU, Armchro.exe | 0.078% | 0% | -100% |
| Time to open and load all tabs | 7702 ms | 8666 ms | +13% |
| Script round trip (median) | 1.3 ms | 1.4 ms | +8% |
| Frame round trip (median) | 1.4 ms | 1.4 ms | 0% |
| Largest event-loop delay in the page | 13.5 ms | 13.3 ms | -1% |
| Tab switch until drawn (median) | 33.7 ms | 31.7 ms | -6% |
| Tab switch until drawn (95th percentile) | 43.2 ms | 41.1 ms | -5% |

Private memory by process role (v030 -> v040, MB):

| Role | Count | v030 | v040 |
|---|---:|---:|---:|
| ui | 1 / 1 | 110.2 | 77.3 |
| browser | 1 / 1 | 92.4 | 92.6 |
| gpu | 1 / 1 | 347.5 | 336.4 |
| renderer | 11 / 11 | 495.9 | 498 |
| utility | 2 / 2 | 25.9 | 25.9 |
| crashpad | 1 / 1 | 3 | 3 |

