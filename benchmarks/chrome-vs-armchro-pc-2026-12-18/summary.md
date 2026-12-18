# Armchro 0.4.1 vs Google Chrome on the 2-core laptop (3 alternating rounds, 2026-12-18)

- tools\benchmark.ps1 run three times via tools\perf\chrome-vs-armchro-pc.ps1 (PR 2): rounds 1-2 at 21:21, round 3 at 22:46 after an interruption (same build, same settings)
- Armchro: 0.4.1 release build (0.4.1); Chrome 159.0.8154.60; fresh temporary profiles; 5 real tabs

| Browser | Window shown (s) | Processes | Private memory (MB) | Working set (MB) | Idle CPU (%) |
|---|---:|---:|---:|---:|---:|
| Armchro | 1.43 | 14 | 966 | 983.9 | 0.85 |
| Chrome | 0.62 | 18 | 873.1 | 1496.8 | 0.86 |
