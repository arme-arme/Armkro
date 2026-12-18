# Third-party notices

Armchro's own code is licensed under the GNU General Public License v3.0 (see [LICENSE](LICENSE)). It uses or
ships the following components under their own licenses, all compatible with GPLv3:

| Component | Used for | License |
|---|---|---|
| Microsoft.Web.WebView2 (SDK and loader) | Windows web engine bindings | BSD-3-Clause style (Microsoft Corporation) |
| Microsoft Edge WebView2 Runtime | Windows web engine | Part of Windows / installed by Microsoft, not shipped by Armchro (a system library under GPLv3 section 1) |
| Android System WebView | Android web engine | Part of Android, not shipped by Armchro |
| .NET runtime, WPF, System.Management | Runtime and libraries | MIT |
| Microsoft.Data.Sqlite | Database access | MIT |
| SQLitePCLRaw | SQLite bindings | Apache-2.0 |
| SQLite | Database engine | Public domain |
| xUnit, Microsoft.NET.Test.Sdk, coverlet (tests only) | Unit tests | Apache-2.0 / MIT |

Filter lists are downloaded at run time from their publishers and stay under their own licenses. The snapshot in
`benchmarks/fixtures-2026-12-04/` is kept unchanged, with each list's license header, only for benchmarking:
EasyList and EasyPrivacy (GPLv3 or CC BY-SA 3.0, The EasyList authors), and the malware-filter lists
(Malicious URL Blocklist based on URLhaus by abuse.ch, and the Phishing URL Blocklist built from OpenPhish, IPThreat and PhishTank; see each file's header for its license).
