# Filter-list snapshot used by every benchmark since 0.4.0

The four default lists as Armchro downloaded them on 2026-12-04, and the 72,000-request corpus built from them
(`corpus.txt`). Every comparison between versions must use exactly these files, so results stay comparable.

| File | List | Network / other rules |
|---|---|---|
| `easylist.txt` | EasyList | ads, element hiding |
| `easyprivacy.txt` | EasyPrivacy | trackers |
| `urlhaus.txt` | Malicious URL Blocklist (URLhaus, malware-filter) | 130,181 host+path rules |
| `phishing.txt` | Phishing URL Blocklist (malware-filter) | hosts and host+path rules |

Together: 299,848 network rules and 24,178 element-hiding rules. Each list keeps the license stated in its own header;
they are stored here unchanged, only for benchmarking.

The harness reads them from `%LOCALAPPDATA%\Armchro-dev\perf\fixtures` by default; copy this folder there on a new
PC, or pass `--fixture benchmarks\fixtures-2026-12-04`.
