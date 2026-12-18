# Armchro 0.3.0 - security, reliability and compatibility test report

Date: 2026-12-03. Test PC: Windows 10 Pro 22H2, Intel Core i7-7500U, WebView2 Runtime 150.0.4078.83,
Microsoft Defender real-time protection on.

0.3.0 adds no features. Every issue below was reproduced on 0.2.0 by a test (or by code review where noted),
fixed, and is covered by a regression test that now passes. The complete code change is in
[changes-0.2.0-to-0.3.0.diff](changes-0.2.0-to-0.3.0.diff) (src and tools); the sections below name the
files and functions involved.

**This report does not claim Armchro is "fully secure".** See [What was not tested](#what-was-not-tested) and
[Open issues](#open-issues).

## Summary

| # | Issue | Severity | Status |
|---|---|---|---|
| T-1 | Two download tests timed out (cause: test data flagged by Microsoft Defender) | Test defect | Fixed (test data) + app now reports antivirus blocks |
| 1 | Profile deletion failed; data stayed on disk while the profile disappeared from the list | High | Fixed |
| 1b | The engine sometimes left a deleted profile's cookies, cache and storage on disk | Medium | Fixed (removed at the next start) |
| 2 | Passwords from `user:password@host` addresses stored in history and session files | Medium | Fixed |
| 3 | Programs held by SmartScreen stayed "in progress" forever, with no way to decide | High | Fixed |
| 4 | Dangerous-file detection: ~35 risky types missed; only one signal (the extension) | Medium | Fixed |
| 5 | Invisible and blank-looking characters (Hangul fillers etc.) kept in file names | Low | Fixed |
| 6 | Blocking skipped cross-site iframes, shared workers and service workers | High | Fixed |
| 6b | Restored tabs loaded before the full lists (incl. malware lists) on slow PCs | High | Fixed |
| 6c | First run: full lists downloaded only after 20 s, without telling the user | Medium | Fixed (limited protection in the first seconds is now stated) |
| 7 | Search suggestions shared cookies and connections between profiles | Medium | Fixed |
| 8 | Malformed or truncated list updates replaced good lists; hostile lines could block/unblock everything | Medium | Fixed |
| 9 | Typed text discarded silently on tab close, window close, exit and unload | High | Fixed |
| 10 | Installer: no integrity or signature check, no rollback, uninstall reported success it could not verify | Medium | Fixed |
| 11 | Portable copy handed its addresses to another Armchro with different profiles | Medium | Fixed |
| 12 | Session could not be saved when a window position was NaN/infinite | Low | Fixed |
| 13 | Toolbar icon buttons have no accessible names (screen readers) | Medium | Fixed in the release-readiness phase (R-6) |

No critical issues were found. All high-severity issues are fixed and their regression tests pass.

> **Update:** the final release-readiness phase found and fixed further problems (one of them a regression
> introduced by fix 6, and one in fix 3's Review button). They are documented in
> [RELEASE_READINESS_0.3.0.md](RELEASE_READINESS_0.3.0.md), which supersedes the test totals and package hash below.

---

## T-1. The two timed-out download tests

- **Original failure:** `OpeningAFlaggedDownloadAsksFirst` and `PrivateWindowDownloadsLeaveNoBrowsingTrace`
  timed out (downloads never completed). They passed in isolation hours later.
- **Investigation:** three hypotheses were tested and ruled out by experiment: test order (the exact failing
  sequence passed when repeated), a Defender scan backlog (150 files written in a burst did not slow
  downloads), and SmartScreen overload (59 held reputation checks, then normal downloads completed in ~1 s).
  The Microsoft Defender event log for the failure window showed the cause: **69 detections of
  `Trojan:Script/ObfusScript.A!ml`** on the test downloads (`...\private.zip` etc.), a cloud sample upload
  (event 2050) and 12 quarantines.
- **Root cause:** the test server's default download body was `MZ e2e test file, harmless text`. That is a
  fake Windows-program header followed by text, which Defender's machine-learning model classified as
  obfuscated malware. Once flagged, every download using that content was quarantined while it was being
  saved. The earlier explanation, that "Interrupted" rows were caused by Chromium's multiple-downloads limit,
  was wrong: those were quarantines too.
- **Fix (tests):** downloads contain plain text by default (`TestServer.PlainBody`). Tests needing real
  program bytes use a Microsoft-signed Windows program (`whoami.exe`). Waits print full diagnostics
  (`ArmchroInstance.DiagnoseAsync`) instead of timing out silently. No timeout was increased.
- **Fix (browser):** a download blocked by antivirus, SmartScreen or policy (`FileMalicious`,
  `FileSecurityCheckFailed`, `FileBlockedByPolicy`) is shown as **Blocked** with the reason and logged as a
  security event, instead of "Failed" (`DownloadService.OnStateChanged`).
- **Second flaky case, found in the final run:** the download matrix timed out once on "ZIP containing a
  disguised program". Defender reported nothing. Repeated measurements showed the engine holding the ZIP in
  its Windows attachment and antivirus stage for 2.9 s, 1.8 s and 11.7 s: a variable-length cloud check, not
  a decision waiting for the user. Armchro labelled it correctly ("Waiting for the security check to
  finish"). The test had applied one 20-second limit to two different states. It now distinguishes them:
  20 s without progress for a normal download; for the antivirus stage, Defender's documented maximum for
  cloud "block at first sight" checks (60 s, plus margin). It also asserts the label shown during the check,
  and logs every measured duration.
- **Regression test:** `DownloadSecurityTests.AntivirusBlockIsReportedAsBlocked` downloads the EICAR
  anti-malware test file (harmless by design, assembled at run time). It expects *Blocked* and the file gone.
  It passes.

## 1. Profile deletion (High)

- **Reproduction:** open profile B, close its window, delete B from another profile (`DeleteProfileAsync`).
- **Original failure:** `IOException: The process cannot access the file 'profile.db' because it is being used
  by another process`. By then `ProfileManager.Delete` had already removed B from `profiles.json`, so the
  profile vanished from the list while its history, bookmarks, settings and session stayed on disk.
- **Root cause:** `ProfileContext.Dispose()` never released SQLite's connection pool (pooled connections keep
  `profile.db`, `-wal` and `-shm` open), and the profile was removed from the list *before* its folder was
  deleted.
- **Fix:**
  - `ProfileDatabase` is now `IDisposable` (`SqliteConnection.ClearPool`, refuses use afterwards), and `ProfileContext.Dispose` disposes it.
  - `ProfileManager.Delete` marks the profile `PendingDeletion` first, deletes the folder with retries, and only then removes the entry. If files remain, it returns them: the profile stays listed as "deletion not finished", can't be opened (`Get`/`ActiveProfiles` exclude it), and the deletion is completed at the next start before any profile opens.
  - `AppServices.DeleteProfileAsync` closes the windows and releases the files first, then marks the engine profile for deletion (`CoreWebView2Profile.Delete()`, which the engine completes when its process exits), then deletes Armchro's data. `ProfilesWindow` reports leftovers or an engine refusal.
- **Regression tests (pass):**
  - E2E: `ProfileIsolationTests.DeletingAProfileRemovesItsEngineData`, which also checks that the engine's `WV2Profile_<id>` folder is gone after a restart.
  - E2E: `IncompleteProfileDeletionIsReportedAndFinishedAtNextStart`, which holds a file open.
  - Unit: `ProfileTests` (4 tests).

### 1b. Engine data of a deleted profile left on disk (Medium, found in the final run)

- **Original failure:** with fix 1 in place, `DeletingAProfileRemovesItsEngineData` still failed in 2 of 4
  repetitions. The deleted profile's engine folder `Engine\EBWebView\WV2Profile_<id>` was still there after
  Armchro exited **and after the next start**. In one run the whole folder was left (202 entries: cache, cookie
  and storage databases); in another, a LevelDB database (`Platform Notifications`) that a helper process held
  open.
- **Root cause:** WebView2's `CoreWebView2Profile.Delete()` marks the profile and deletes its folder when the
  browser process exits, retrying "at future browser process starts". Measured on WebView2 150, this does not
  always happen, and the retry did not occur within a normal session either.
- **Fix:** Armchro records the ids of deleted profiles (`AppSettings.PendingEngineProfileDeletions`) and,
  at every start *before the engine starts*, removes their folders itself, keeping the record until the folder
  is really gone (`AppServices.PurgeDeletedEngineProfiles`).
- **Regression test (passes, 8 of 8 repetitions):** `DeletingAProfileRemovesItsEngineData` checks the folder
  is gone after the next start and the record is cleared. Between the deletion and the next start, the data
  of a deleted profile can still be on disk. This is stated in the profile list's behaviour (see
  PRIVACY_AND_SECURITY.md).

## 2. Credentials in stored addresses (Medium)

- **Reproduction:** open `http://e2e:pw@a.localhost:<port>/basic?challenge=1`.
- **Original failure:** `history_urls` contained `e2e:pw@`. The tab title, the address bar and `session.json`
  showed it too.
- **Root cause:** tab addresses were taken verbatim from the engine (`CoreWebView2.Source`, which keeps the
  user-info part) and passed unchanged to every store.
- **Fix:**
  - `Core/Navigation/UrlPrivacy` (`StripCredentials` for addresses, `RedactText` for free text).
  - Applied at the source (`BrowserTab.Url`/`Title`, so the address bar never shows the password) and in every store as a second layer: `HistoryRepository`, `BookmarkRepository`, `DownloadRepository`, `SecurityEventRepository`, `SessionStore.Save`, `DownloadService`, `NetworkMonitor`.
  - The engine keeps the credentials it needs for the page itself.
- **Regression tests (pass):**
  - E2E: `ProfilesAndPrivateWindowsShareNothing`, which checks history, `session.json`, Armchro's logs and the engine's own `History`, `Visited Links`, `Network Action Predictor` and `Top Sites` files.
  - Unit: `UrlPrivacy_StripsOnlyTheSignInPart` (13 cases) and `PersistedAddresses_NeverContainPasswords`.

## 3. SmartScreen held downloads (High; fails safe)

- **Reproduction:** download any unrecognised `.exe` (for example `unknown-tool-<random>.exe`).
- **Original failure:** the item stayed "in progress" forever. A screen capture with the engine's own download
  panel enabled showed why: *"unknown-tool.exe isn't commonly downloaded. Make sure you trust it before you
  open it."* SmartScreen was waiting for the user to choose Keep or Delete, a choice that exists only in that
  panel, and Armchro hid that panel for all downloads (`e.Handled = true`). With the panel hidden, the engine's
  list was empty. The same happened for `.msi .js .jse .vbe .scr .com .pif .jar .cpl .dll .ocx .sys .gadget
  .website .msu`.
- **Fix (`DownloadService`):**
  - For every file that can run code, the engine's download panel is shown (`Handled = false`). It opens by itself with SmartScreen's verdict.
  - Armchro's list mirrors the item, says "Waiting for your decision · Microsoft Defender SmartScreen checked this file", and offers **Review**, which reopens the panel (`OpenDefaultDownloadDialog`).
  - Held detection is based on measured engine behaviour: the engine reports 0 bytes for a held file while the complete file is already at its path.
  - Armchro never accepts or bypasses SmartScreen; `IsReputationCheckingRequired` stays on.
- **Regression test (passes):** E2E `SmartScreenDecisionIsShownToTheUserAndNeverTakenForThem`. The panel opens
  by itself, Review reopens it after it was closed, the file stays held for as long as nobody decides, and
  Cancel removes it.
- **Not automated:** the panel's own Keep and Delete buttons are drawn by the engine and are not exposed to UI
  Automation, so a test cannot press them. The screenshot taken by the test shows the panel. The path back
  into Armchro (the engine's state change to completed or cancelled) is the same code the other download
  tests exercise.

## 4. Dangerous-file detection (Medium)

- **Original failure (matrix of 92 risky types):** not flagged:
  - `.xbap .jnlp .vb .wsc .ps1xml .ps2 .ps2xml .psc1 .psc2`
  - `.msh .msh1 .msh2 .mshxml .msh1xml .msh2xml .ocx .website .shb .shs .searchconnector-ms`
  - `.hlp .ins .isp .mde .ade .adp .mdb .accde .pyz .pyzw .pyc .pl .rb .wsb .theme .themepack .rdp .msu`
  - Also not flagged: `photo.jpg` served as `application/x-msdownload`, `setup.ｅｘｅ` (full-width letters) and `setup6․exe` (one-dot leader).
- **Root cause:** one signal only, the literal last extension against a short list.
- **Fix (`Core/Security/DownloadRiskAnalyzer`, several independent signals):**
  - the extension Windows will actually use (trailing dots and spaces ignored), against Microsoft's Outlook Level-1 blocked list plus shortcut, package and disk-image types;
  - a look-alike form of the name (NFKC compatibility folding, invisible characters removed, dot look-alikes mapped to `.`);
  - double extensions and padding;
  - the server's MIME type;
  - after completion (`AnalyzeContent`), a real Windows-program header behind a harmless name, and programs or disguised names inside ZIP archives;
  - an insecure source.

  Warnings ("ask before opening") cover dangerous types and disguise signals; ordinary files stay quiet.
- **Regression tests (pass):**
  - E2E: `DisguisedAndExecutableDownloadsAreCaughtWhateverTheEncoding`, about 130 real downloads checked against invariants including "no false alarm on ordinary files".
  - Unit: `Analyze_CombinesNameMimeAndLookAlikeSignals` (20 cases) and `AnalyzeContent_FindsProgramsBehindHarmlessNamesAndInsideArchives`.

## 5. Hangul and other invisible characters in file names (Low)

- **Investigation:** `statement.pdf` + three U+3164 HANGUL FILLER + `.exe` was saved with the fillers. They
  render as blank space, so the name reads like "statement.pdf   .exe". It was **still flagged**, because the
  real extension is `.exe`. So this was a display deception, not a bypass of the executable check. The
  engine already replaces bidirectional and zero-width characters with `_`; it does not do so for blank-looking
  *letters* (U+3164, U+115F, U+1160, U+FFA0, U+2800), unusual spaces, or runs of spaces.
- **Fix:** `SanitizeFileName` makes every invisible character a visible `_`:
  - format, control, private-use, Hangul fillers, braille blank, variation selectors and tag characters;
  - removing them instead could join `e_xe` into `exe`.

  It also turns unusual whitespace into one ordinary space, collapses padding, and normalizes to NFC.
  Look-alikes that imitate a program are flagged (issue 4).
- **Regression tests (pass):** E2E matrix rows for RLO/RLI/RLM, ZWSP, ZWJ, word joiner, soft hyphen, BOM,
  Mongolian vowel separator, tag characters, three Hangul fillers, braille blank, space, em-space, ideographic
  space and no-break-space padding, full-width letters, one-dot leader, full-width full stop, and NFD. Unit
  `SanitizeFileName_Cases` (19 cases).

## 6. Blocking of iframe and worker requests (High)

- **Reproduction:** a page on `a.localhost` with a list containing `||ads.localhost^`. The page has an image,
  a same-site iframe, a cross-site iframe (`b.localhost`), a dedicated worker, a shared worker and a service
  worker, each requesting `ads.localhost`.
- **Original failure:** requests from the **cross-site iframe, the shared worker and the service worker
  reached the ad server**. Because the same path is used for the malware and phishing lists, those lists did
  not apply to them either.
- **Root cause:** `AddWebResourceRequestedFilter(uri, context)` is deprecated ("does not behave as expected for
  iframes") and covers no service-worker or shared-worker requests.
- **Fix:**
  - Every web view registers the current overload with `RequestSourceKinds.Document` (page, all iframes, dedicated workers).
  - Exactly one live web view per engine profile (normal and private separately) also registers `ServiceWorker | SharedWorker`, as the SDK requires; the role is handed over when that web view closes (`ProfileContext.EnsureWorkerRequestFilter`).
  - Worker requests are judged with the worker's site as first party (`ContentBlocker.OnWorkerResourceRequested`).
- **Regression test (passes):** E2E `RequestsFromFramesWorkersAndServiceWorkersAreFiltered`. It checks that
  every source made its harmless request, and that no request reached the ad host.

## 6b. Filter lists before restored tabs (High)

- **Reproduction:** restore a session of two tabs while building the lists takes 8 s. The build was slowed
  with a test-build-only delay, which simulates a slow PC.
- **Original failure:** `/track.gif`, `/ad.js` from iframes and workers reached the ad server. The first
  navigation waited at most 3 s, then pages loaded with only the small built-in lists, **without the malware
  and phishing lists**.
- **Fix:** `NavigateTab` does not navigate to a web page until the full lists are active
  (`NavigateWhenFiltersReadyAsync`). As a safety net for a build that never finishes, after 60 s Armchro
  continues and shows "Pages opened now are not fully protected"; it does not claim protection it lacks.
- **Regression test (passes):** E2E `RestoredTabsWaitForTheFullFilterLists`.

## 6c. First run without any downloaded list (Medium)

- **Found by:** the first-run check of the release package (below). With an empty data folder the first page
  loaded at +2.6 s with only the 92 built-in rules, and the full lists, including the malware and phishing
  lists, started downloading only when the 20-second update timer fired. SmartScreen URL reputation was
  active all along.
- **Fix:** `AppServices.Start` starts the download immediately when an enabled list has never been
  downloaded. Page loads are not blocked, because they would be blocked indefinitely when offline. Instead
  the window says: "Downloading the ad, tracker and dangerous-site lists for the first time. Until they are
  ready, only Microsoft Defender SmartScreen and Armchro's small built-in lists protect you."
- **Regression test (passes):** E2E `FirstRunDownloadsTheListsImmediatelyAndSaysProtectionIsLimited`. The
  download starts within 10 s (it no longer waits 20 s), the notice is shown, and the list blocks once
  loaded.
- **Remaining:** pages opened in those first seconds of the very first start are protected only by SmartScreen
  and the built-in lists. This is stated, not hidden.
- **Follow-up (clean-Windows test, 2026-12-04):** the notice stayed after the lists were active. It now closes
  once they are (a short confirmation replaces it), or turns into a warning naming the lists that could not be
  downloaded, which closes after a later successful attempt. E2E: the test above now checks that the notice
  closes, and `FirstRunDownloadFailureIsReportedAndClearedByALaterDownload` covers the failure case.

## 7. Search suggestions and private state (Medium, opt-in feature)

- **Original failure:** one static `HttpClient` with the default handler served every profile. It has a
  cookie jar and a shared connection pool, so a suggestion server could set a cookie in profile A and receive
  it from profile B, or link the profiles through a reused connection. Shown by the unit test
  `DefaultHttpClient_ResendsCookies_...`. The user agent also carried Armchro's version.
- **Fix:** `Core/Net/PrivateHttp` (`UseCookies = false`, own connection pool, no version), one client per
  profile (`ProfileContext.SuggestionClient`). Private windows never request suggestions (unchanged). The
  filter-list downloader uses the same cookie-less client.
- **Regression tests (pass):** E2E `SearchSuggestionsShareNoCookiesOrConnectionsBetweenProfiles`. A server
  sets a tracking cookie on every reply; it is never sent back, and requests from the two profiles share no
  connection. Unit `PrivateClient_NeverSendsCookiesBack`.

## 8. Filter-list updates (Medium)

- **Original failure (code review, confirmed by tests):**
  - Validation was "does not start with `<!DOCTYPE`/`<html` and has 5 lines".
  - A body without Content-Length was read completely before the 40 MB check.
  - A downloaded list containing `|http`, `$script` or `*$third-party` would block every request (or every script) on every site; `@@*$script` would switch blocking off.
  - 200 lines of prose were accepted as 200 "rules".
- **Fix:**
  - Bounded streaming read.
  - `FilterListValidation.Check` rejects binary data, HTML/XML, JSON error bodies, lists that are mostly not rules, and lists that shrank below 30% of the last good copy (truncation).
  - The cache file is replaced only after validation, through an atomic rename; temporary files are cleaned up.
  - `FilterParser` rejects patterns with spaces (never a URL) and rules that would apply to every request on every site, unless limited with `$domain=` or blocking only pings. Measured on the real lists: EasyList, EasyPrivacy, URLhaus and the phishing list load exactly the same rule counts as before.
- **Regression tests (pass):**
  - Unit: `FilterUpdateTests`, 14 bad responses each leaving the cached list byte-identical (captive portal, XML, JSON error, empty, whitespace, binary, truncated, prose, 404, 500, timeout, refused connection, 41 MB with and without length), plus good update and hostile lines.
  - E2E: `FailedListUpdateKeepsBlockingWithTheLastGoodList`.

## 9. Typed text when closing or unloading (High)

- **Reproduction:** type into a textarea, close the tab; type, close the window; type, choose "Unload".
- **Original failure:** all three discarded the text silently. Closing the only window exited Armchro.
  Automatic unloading (timer, memory pressure) did not consider typed text at all.
- **Fix (`MainWindow.UnsavedWork`, `Core/Performance/TabLifecyclePolicy`):**
  - Every document, including cross-site iframes, counts trusted user input from its start.
  - Before closing or unloading, Armchro checks each frame for form fields that differ from their original value, or editors holding text. Search and password fields are not counted.
  - Closing a tab, a window or Armchro, and "Unload" in the menu or Performance manager, ask first ("Discard typed text?"). Page-initiated `window.close()` and Windows sign-out do not ask.
  - Timer and memory-pressure unloading skip such tabs, and tabs that can't be checked.
  - A sleeping tab is judged by the check taken just before it slept.
  - Also not unloaded automatically: tabs using the camera, microphone or screen sharing, and tabs that played sound in the last 10 minutes.
- **Regression tests (pass):**
  - E2E: `UnsavedWorkTests` (3 tests), covering a textarea, a rich-text editor and a cross-site iframe; menu unload; sleep then timer unload; memory pressure at 97%; window close; and no question for a tab without typed text.
  - Unit: `TabPolicyTests` (18 cases, including repeated pressure running out of candidates).
- **Limits:** text typed and then cleared counts as no work. Unsaved state that is not form input (for
  example a canvas drawing) is not detected. Pages are never reloaded with their form contents: WebView2
  offers no API to save form state, so after a crash typed text is lost.

## 10. Installation, update, rollback, uninstall (Medium)

- **Original state:**
  - `install.ps1` copied the exe over the old one: no integrity or signature check, no way back, and a failed copy left a broken installation.
  - `uninstall.ps1` deleted the program folder in a detached `cmd` two seconds later, so it could not verify the result. With `-RemoveUserData` it reported "removed" even when files were locked, and it removed the "start with Windows" entry even if it belonged to another copy.
- **Fix:**
  - `install.ps1` checks `SHA256SUMS.txt` (written by `build-release.ps1`) and the Authenticode status (refuses `HashMismatch` and other broken states, and signed → unsigned). It refuses silent downgrades and Armchro running from the install folder, installs via a verified `.new` copy, keeps `Armchro.previous.exe`, undoes itself on failure, offers `-Rollback`, and writes `install.json`.
  - `uninstall.ps1` re-runs from a temporary copy so it can delete and verify synchronously. It waits for Armchro and engine processes and never kills them, only removes its own startup entry, lists leftovers, and exits with code 1 on partial removal.
- **Regression tests (pass, sandboxed, real 0.2.0 and 0.3.0 release executables):** `InstallerTests` (6).
  These cover install, update, downgrade refusal, rollback, a flipped byte in the package, a signed program
  tampered after signing with checksums regenerated (refused for `HashMismatch`), signed → unsigned refusal,
  replacement failing mid-way (undone), an exclusive lock (nothing changed), uninstall from the installed
  copy, data kept by default, a locked data file reported (exit 1), complete removal, and another copy's
  startup entry left alone.
- **Signatures:** releases are **not code signed** (no certificate is available). The installer says so, and
  the release notes publish the zip's SHA-256 for manual verification.

## 11. Portable copies (Medium)

- **Original failure (0.2.0 release exe):** with Armchro running, a copy started with another
  `ARMCHRO_DATA_DIR` exited after 297 ms. It had handed its command line to the running instance, which opened
  the address in *its* profiles, and its own data folder was never created.
- **Root cause:** the single-instance mutex and pipe were keyed by Windows user only.
- **Fix:** keyed by user **and** data folder (`SingleInstance`).
- **Regression test (passes):** E2E `PortableTests` checks that two copies run side by side, and that a launch
  on the same folder still forwards.

## 12. Session save with non-finite window positions (Low)

Found by a unit test: `WindowSession` uses NaN for "not set", and WPF can report infinite bounds for some
maximized windows. The JSON writer threw, so the session file was not written. Fixed by allowing named
floating-point literals in `JsonStore`. Regression test: `PersistedAddresses_NeverContainPasswords` (session
part). Not observed in the running app; this was a latent fault.

---

## Release checks

- **Automation channel:** `tools/verify-release.ps1` searches the release exe for the test-hook code in UTF-8
  and UTF-16. Result: *"no test automation channel"* in `publish\Armchro.exe` 0.3.0. The same check finds 5
  markers in the test build, which shows the check works. `build-release.ps1` runs it and fails the build if
  anything is found.
- **Unit tests:** 204 pass: the 108 tests of 0.2.0 (107 unchanged; one deliberately changed, see issue 5) and
  96 new tests.
- **End-to-end tests:** see [Results](#results).

## Results

Final runs on the release candidate (2026-12-03):

| Suite | Result |
|---|---|
| Unit tests (`tests/Armchro.Tests`) | **204 / 204 passed**: the 108 from 0.2.0 (107 unchanged, 1 deliberately changed) and 96 new |
| End-to-end tests (`tests/Armchro.E2E`, test build) | **24 / 24 passed** (plus the scratch probe, which does nothing unless enabled) |
| Release automation-channel check (`tools/verify-release.ps1` on `publish\Armchro.exe` 0.3.0) | **passed**: no test hooks in the release |
| First run of the release package | **passed**: see below |
| Portable copy beside another instance | **passed** (`PortableTests`; 0.2.0 failed: its copy exited after 297 ms) |

First run of `Armchro-0.3.0-win-x64.zip` (freshly extracted, sandbox install, empty data folder, real
internet filter lists):
- Package integrity verified; the exe is reported as not digitally signed.
- Installed, and the window appeared after 2.1 s.
- 299,285 network and 24,176 cosmetic rules active after the first download (final package).
- No "TEST BUILD" line in the log.
- Clean exit (code 0, no crash marker left).
- `uninstall.ps1 -RemoveUserData` removed and verified everything, exit 0.

The complete end-to-end suite passed in the final run (all 24 tests). Two earlier full runs each had one failure, both investigated and fixed rather than retried: the ZIP antivirus-check timing (see T-1) and the engine leaving a deleted profile's data (issue 1b).

In the final first run, EasyList and EasyPrivacy were already downloaded before the first page finished loading (+2.7 s), which shows fix 6c working.

## What was not tested

- **A clean Windows installation.** Windows Sandbox is not installed on the test PC (enabling it needs
  administrator rights and a restart), and no virtual machine was available. Instead, the release package was
  tested as on a first run: freshly extracted, integrity-checked and installed into a sandbox folder, then
  started with an empty data folder that downloaded its filter lists from the internet, and uninstalled. The
  WebView2 Runtime and .NET were present on the test PC in every case, so "runtime missing" was not tested.
- **WebView2 crash and update paths** (renderer, GPU or browser-process crashes; runtime updated while running;
  runtime missing) were not part of this round.
- **SmartScreen's own Keep/Delete buttons** cannot be driven by a test (see issue 3).
- **Real Google sign-in** in two profiles; isolation was tested with cookies, storage and HTTP authentication.
- **Code signing** (no certificate).

## Open issues

- **13. Accessibility (Medium, not a security issue):** toolbar icon buttons have empty accessible names, and
  tabs are announced as `Armchro.App.Browser.BrowserTab`. Found while inspecting the UI Automation tree; not
  fixed in 0.3.0.
