# Armchro 0.3.0 - release-readiness report

Date: 2026-12-03, updated 2026-12-04 (clean-Windows test and its two fixes). Test PC: Windows 10 Pro 22H2 (10.0.19045), Intel Core i7-7500U, WebView2 Runtime
150.0.4078.83, Microsoft Defender real-time protection and SmartScreen on. This is the final reliability phase
after [SECURITY_TESTING_0.3.0.md](SECURITY_TESTING_0.3.0.md). No features were added.

**Armchro is not described as fully secure.** This report separates what was tested from what was not; read
[Untested areas](#untested-areas), [Known limitations](#known-limitations) and
[Security issues still open](#security-issues-still-open) before publishing.

## Release identity

| | |
|---|---|
| Version | 0.3.0 |
| Build identifier | `0.3.0+src.b680a575152a` (also the product version of `Armchro.exe`) |
| Source tree SHA-256 | `b680a575152aa8f8ed484c9bdab5a7f07856c159d35376fb50f5e869aa80f70b` (102 files: `src\`, `tools\*.ps1`, `Directory.Build.props`, `Armchro.slnx`) |
| Package | `dist\Armchro-0.3.0-win-x64.zip`, 64,201,370 bytes |
| Package SHA-256 | `D477204E41C9300970C9A33DF43DBA8BDA6C29A7A6CDD0A99A160E8B096F7867` |
| `Armchro.exe` SHA-256 | `C892367F11B2E62E97C56EFC2CAB67A16DAD8C0C73A97700ADED3F9A43151CCE` (154,665,930 bytes) |
| Replaces | build `0.3.0+src.3b954c635e43` (package `9CD8A337…0591`), which had findings R-13 and R-14; never published |
| Digital signature | **Not signed** (measured: `Get-AuthenticodeSignature` = `NotSigned`). The manifest says `"signed": false`. |
| Manifest | `RELEASE-MANIFEST.json` in the package (covered by `SHA256SUMS.txt`) and `dist\Armchro-0.3.0-win-x64.release.json` (adds the zip's checksum) |
| Runtime | self-contained .NET 10.0.404, win-x64; WebView2 SDK 1.0.4370.26; uses the installed Evergreen WebView2 Runtime |
| Test automation channel | absent from the release exe (`tools\verify-release.ps1`, run by the build) |

## Verdict

- **No open issue of critical or high severity is known.** One high-severity regression (R-1) and one
  high-severity workflow failure (R-5) were found in this phase and fixed; both have passing regression tests.
- **Clean Windows: tested on one clean system.** On a fresh Windows 10 (Windows Sandbox, build 19041): without
  the WebView2 Runtime Armchro installs, says clearly that the runtime is missing and uninstalls cleanly; with
  Microsoft's runtime installed (158.0.4370.61) it installs, browses, downloads and activates the filter lists,
  restores its tab after a restart, and uninstalls without leftovers. This covers one Windows 10 image, not
  Windows 11 or other configurations. Not done: a real WebView2 Runtime update while Armchro runs, a real screen
  reader, code signing.
- **The two findings of the clean-Windows test are fixed** in this build (R-13, R-14) and both fixes were
  re-checked in Windows Sandbox on the final package (runs 3 and 4), as well as on this PC and in the end-to-end
  tests.
- Publishing is still blocked on the GitHub sign-in (nothing has been uploaded).

## Findings of this phase

| # | Problem | Severity | Status | Regression test |
|---|---|---|---|---|
| R-1 | After the engine's browser process failed, recovery stopped half-way; dead pages stayed, an error box appeared every 30 s and blocked closing Armchro. **Regression from 0.3.0 fix 6.** | High | Fixed | `CrashRecoveryTests.ABrowserProcessFailure_KeepsEveryTabAndWindow_AndBlockingAfterTheRestart` |
| R-2 | The same unexpected error was shown as a new modal box every time it recurred | Medium | Fixed | covered by R-1's test (log must contain no unhandled errors) |
| R-3 | An engine that keeps failing would be restarted endlessly by reloading the visible page | Medium | Fixed | `CrashRecoveryTests.RepeatedBrowserProcessFailures_DoNotRestartPagesEndlessly` |
| R-4 | A frozen or busy page was closed/unloaded without a question although it might hold typed text | Medium | Fixed | `CrashRecoveryTests.AHungPageWithPossiblyTypedText_IsNeverClosedWithoutAsking` |
| R-5 | SmartScreen "Review" did not show the Keep/Delete panel when the download's tab was in the background or closed, or after the engine reported an undrawn panel as open | High | Fixed | `DownloadSecurityTests.Review_ShowsThePanel_FromABackgroundTabAndFromAClosedTab` (checks the screen pixels) + manual check below |
| R-6 | Accessibility: icon buttons without names, toolbar not reachable by keyboard, focus invisible on dark themes, tabs and list rows announced as type names, warnings not announced | Medium | Fixed (not tested with a real screen reader) | `AccessibilityTests` (2 tests) + manual keyboard check |
| R-7 | Profile deletion was not recorded before files were removed; an interruption could leave a half-deleted profile that could still be opened | Medium | Fixed | `ProfileCleanupTests.DeferredCleanup_LockedFilesAndInterruptions_NeverTouchAnotherProfile`, unit `MarkForDeletion_IsRecordedBeforeAnythingIsRemoved_AndFinishedAfterAnInterruption` |
| R-8 | The startup cleanup trusted `app.json`: an entry such as `..\..\Profiles` or the id of an existing profile would have been deleted | Medium (needs write access to the user's data folder) | Fixed | `ProfileCleanupTests.DamagedPendingDeletionEntries_DeleteNothingElse`, unit `UnsafeIds_AreRejected` |
| R-9 | Links (junctions) inside a deleted profile's folder | Low (hardening; not reproduced as a bug) | Deletion removes links without following them | unit `Delete_RemovesLinksInsideTheProfile_NeverWhatTheyPointTo`, E2E R-7 test |
| R-10 | No notice when the WebView2 Runtime is updated while Armchro runs (security fixes apply only after a restart) | Low | Notice added; **not tested with a real update** | none |
| R-11 | Crash panel said "Other tabs are not affected" also when the engine itself could not start | Low | Fixed | R-1/R-3 tests check the text |
| R-12 | `install.ps1` and the docs said "every file" was verified; it verifies the three files it installs | Low (accuracy) | Wording fixed | `InstallerTests` |
| R-13 | Clean-Windows test: on a PC without the WebView2 Runtime, `install.ps1` reported success without a warning. Its check read only the registry; Windows Sandbox (and a damaged installation) lists a runtime whose files are missing | Medium (usability) | Fixed: checks the program files; ends with the engine version or "Armchro cannot start yet" and what to install | `InstallerTests.MissingBrowserEngineIsReported`; Windows Sandbox run 3 |
| R-14 | Clean-Windows test: the first-run notice ("Downloading the … lists for the first time. Until they are ready, only … protect you") stayed after the lists were active | Low | Fixed: closes once the lists are active (a confirmation replaces it for 8 s); a failed download is named in a warning that closes after a later successful download | `AdBlockingTests.FirstRunDownloadsTheListsImmediatelyAndSaysProtectionIsLimited` (extended), `AdBlockingTests.FirstRunDownloadFailureIsReportedAndClearedByALaterDownload`; release-package check |

### R-1. Browser-process failure: recovery stopped half-way (High, regression)

- **Reproduction:** open two windows of different profiles, type into a form, end the `msedgewebview2.exe`
  browser process (Task Manager or `Stop-Process`). Test: `ABrowserProcessFailure_…`.
- **Original failure:** the test timed out; the instance never exited. Its log showed
  `InvalidOperationException: The WebView control is no longer valid because the browser process crashed`
  thrown from `ProfileContext.EnsureWorkerRequestFilter` inside `OnEnvironmentLost`, then from
  `ManageBackgroundTabsAsync` every 30 s, each time with a modal "Something went wrong" box.
- **Root cause:** after a browser-process failure the WPF `WebView2.CoreWebView2` property **throws** instead of
  returning null. The service-worker filter hand-over added in 0.3.0 (fix 6) reads that property for every tab
  of every window while the first window is still being recovered, so recovery aborted after the first tab.
- **Fix:** `WebViewExtensions.LiveCore()` returns null for a dead view and replaces all 50 direct reads
  (`src\Armchro.App\Browser\WebViewExtensions.cs`); `EnsureWebViewAsync` handles an engine that fails during
  creation; `AppServices.OnBrowserProcessExited` distinguishes a normal exit from a failure; error boxes are
  shown once per distinct error and never stacked (`App.OnDispatcherUnhandledException`).
- **Result:** all windows keep all tabs (addresses, titles, order), the visible page reloads on a new engine,
  background tabs reload when opened, ads are still blocked after the restart, and the user is told that text
  typed into pages could not be kept.

### R-5. SmartScreen Review did not show the panel (High)

- **Original failure (manual):** in the first manual session the engine reported
  `IsDefaultDownloadDialogOpen = true` while nothing was drawn (confirmed with an independent screen capture);
  pressing Review did nothing, so the user could not reach Keep or Delete. The download stayed pending
  (correctly) but undecidable except by Armchro's Cancel. With a background tab or a closed tab the panel
  belongs to a hidden page and is never drawn.
- **Root cause:** the engine draws its download panel only for a visible page of the front window, and ignores
  "open" while it believes the panel is already open. Review only called `OpenDefaultDownloadDialog()`.
- **Fix:** `MainWindow.ShowEngineDownloadPanel` brings the owning window and tab to the front (for a closed
  tab: shows that tab's kept page, hiding the current page until the panel closes), closes Armchro's own
  download list, waits until the page has painted again (two animation frames, at most 2 s), then closes and
  reopens the engine's panel.
- **How it was found to be timing-dependent:** in one full test run the closed-tab case drew nothing (0 bright
  pixels) although the engine reported the panel open; it had passed twice before. Requesting the panel before
  the just-shown page paints again reproduces the same state as the first manual session. After adding the
  wait, the test passed 17 of 18 repeated runs with the panel drawn every time (≈500 bright pixels); the one
  failing run stopped before the panel checks and its cause was not captured (see Failed).
- **Not fully explained:** the trigger of the first manual failure (download started while another window was
  in front) could not be reproduced on demand in four later attempts. Review now recovers from that state.

## Manual SmartScreen verification

Unknown programs (harmless text files named `*.exe`, from a local test server) in the test build; SmartScreen's
own buttons pressed with the mouse; Armchro's state read through the test channel. Files were never run.

| Step | Expected | Result |
|---|---|---|
| Download an unknown program | SmartScreen holds it; panel opens; Armchro shows "Waiting for your decision" | Pass (after the R-5 fix; see above for the first session) |
| Close the panel without deciding (X) | Download stays pending, file not released | Pass: `InProgress`, held |
| Review in Armchro's download list | Panel shown again | Pass |
| Panel → … → **Delete** | File removed; Armchro shows Cancelled | Pass: file gone, `Cancelled` |
| New tab, then Review | Switches to the download's tab and shows the panel | Pass |
| … → Keep → **Cancel** in SmartScreen's confirmation | Download stays pending | Pass |
| … → Keep → Delete ▾ → **Keep anyway** | File completes; warning kept; Mark of the Web kept | Pass: `Completed`, `ZoneId=3`, warning shown |
| Close the tab while the download is held, then Review | Closed tab's page and its panel shown | Failed with the first fix (panel hidden behind the current page); passes with the final fix (also automated, with a screen-pixel check) |
| Armchro never decides for the user | No automatic Keep | Pass (no code path accepts SmartScreen's warning) |

"Report this file as safe" was not pressed (it sends a report to Microsoft).

## Test results

### Passed

- **Unit tests: 213 / 213** (the 204 from the previous round, unchanged, plus 9 new: profile deletion links,
  partial deletion, write-ahead deletion, 6 unsafe-id cases). Release configuration, run by the build script.
- **End-to-end tests: 37 / 37** in the final run on build `0.3.0+src.b680a575152a` (8.7 minutes; the 24 from
  the previous round plus 13 new: 5 crash/runtime, 2 profile cleanup, 2 accessibility, 1 upgrade/rollback data,
  1 SmartScreen Review, 1 installer runtime check, 1 failed first list download). `DebugProbe` and
  `ManualSession` are not tests (they do nothing unless switched on) and are not counted.
- **Release check:** no test automation channel in the release exe (`verify-release.ps1`, part of the build).
- **Package first-run check** (final zip, install into a temporary folder, empty data folder, real list
  downloads; `dist\first-run-check-20261204`): checksums verified, missing signature reported, installer ends with
  "Browser engine: Microsoft Edge WebView2 Runtime 150.0.4078.83.", window after 2.1 s, EasyList, EasyPrivacy,
  URLhaus and phishing lists downloaded and active (299,770 blocking and 24,178 element-hiding rules; logged
  "First download finished; the full filter lists are active"), first-run notice visible at 5 s and gone at 50 s
  (window captures), no test channel in the log, exit code 0, uninstall removed program, shortcuts, registry entry
  and data.
- **Manual:** SmartScreen workflow (table above); keyboard Tab/Shift+Tab with visible focus ring on the toolbar
  (real key presses in the real window).

New end-to-end tests (all passing in the final run):

| Area | Test |
|---|---|
| Page process crash: only that tab is affected; typed text in other tabs and profiles kept; graphics process failure harmless | `CrashRecoveryTests.APageProcessCrash_AffectsOnlyThatPage_OtherTabsKeepTheirTypedText` |
| Browser process failure: all tabs and windows kept, pages reload, blocking works afterwards | `CrashRecoveryTests.ABrowserProcessFailure_KeepsEveryTabAndWindow_AndBlockingAfterTheRestart` |
| Three failures within a minute: no restart loop; Reload works | `CrashRecoveryTests.RepeatedBrowserProcessFailures_DoNotRestartPagesEndlessly` |
| Frozen page: closing asks; "Stay" keeps it; the rest of Armchro keeps working | `CrashRecoveryTests.AHungPageWithPossiblyTypedText_IsNeverClosedWithoutAsking` |
| Missing WebView2 Runtime: clear message, exit code 2, no data written | `CrashRecoveryTests.AMissingRuntime_IsReportedAndNoDataIsTouched` |
| Deferred cleanup across 4 profiles with locked files, links and an interruption | `ProfileCleanupTests.DeferredCleanup_LockedFilesAndInterruptions_NeverTouchAnotherProfile` |
| Damaged pending-deletion list deletes nothing else | `ProfileCleanupTests.DamagedPendingDeletionEntries_DeleteNothingElse` |
| Names, keyboard reachability and focus ring of every control (window, pop-ups, download rows, warning bar, tabs) | `AccessibilityTests.EveryControl_HasAName_IsReachableByKeyboard_AndShowsFocus` |
| Toolbar with Tab and Shift+Tab | `AccessibilityTests.TheToolbar_CanBeUsedWithTabAndShiftTab` |
| 0.2.0 profile → 0.3.0 → rollback to 0.2.0: cookie, site storage, history, settings, open tab kept | `DataCompatibilityTests.AProfileFrom020_SurvivesTheUpgrade_AndARollbackTo020` |
| SmartScreen Review from a background tab and a closed tab (with on-screen check) | `DownloadSecurityTests.Review_ShowsThePanel_FromABackgroundTabAndFromAClosedTab` |
| Installer: no runtime entry, an entry whose files are missing, and a present runtime (R-13) | `InstallerTests.MissingBrowserEngineIsReported` |
| First list download fails for one list: warning names it; a later download closes it (R-14) | `AdBlockingTests.FirstRunDownloadFailureIsReportedAndClearedByALaterDownload` |

### Failed

- **Final run:** none (unit 213/213, end-to-end 37/37 on build `0.3.0+src.b680a575152a`; the previous build
  `0.3.0+src.3b954c635e43` also passed all of its 35).
- **During this phase** (each investigated; none was fixed by raising a timeout):
  - `ABrowserProcessFailure_…`: real defect R-1 (fixed).
  - `APageProcessCrash_…`: expected the reason "ended by another program"; the engine reports an externally
    ended page process as `Crashed`. Test expectation corrected; the panel text was checked instead.
  - `DeferredCleanup_…` (2 runs): test assumptions — Armchro reopens the last used profile, and a restored
    session adds a background tab before the start-up address. Test fixed to start profile A explicitly and
    follow the visible tab.
  - `EveryControl_…`: real defect — the profile pop-up's rows had no names (fixed). `TheToolbar_…`: real defect
    — an empty, unnamed Tab stop on the bookmarks bar (fixed); plus a wrong test expectation about Tab order.
  - `Review_ShowsThePanel_…`: real defect — the closed tab's panel was reported open but hidden behind the
    current page (fixed; the test now checks screen pixels). Later intermittent: the panel was not drawn when
    requested before the page painted (fixed, R-5). In 18 repeated runs after that fix, 1 failed before reaching
    the panel checks; the error was not captured, so its cause is **unknown**.
  - Full run 1: `DisguisedAndExecutableDownloadsAreCaughtWhateverTheEncoding` — the test channel read a file's
    Mark of the Web while the engine was still writing it (sharing violation in test-only code). Fixed in the
    test channel (shared read with short retries).
  - Full run 2: 4 download tests — **Microsoft Defender quarantined the test files** as
    `Trojan:Script/ObfusScript.A!ml`. Verified outside Armchro: the fixed test text written as `fixed.chm` and
    `fixed.bat` was detected within seconds, the same sentence with a unique token was not. Defender's cloud
    verdict now covers those exact bytes (after earlier sample uploads). Armchro behaved correctly — it showed
    the files as "Blocked (blocked as malware)" — but the tests expected completed files. Fixed in the tests:
    every test download now has unique content. (The earlier timeouts, T-1, had the same cause with a
    different text.)

## Clean-Windows test (Windows Sandbox)

Run on 2026-12-04 with `tools\sandbox-test.ps1`. Windows Sandbox is a fresh, throw-away Windows. Runs 1 and 2 used
the previous build (package `9CD8A337…0591`): as the sandbox comes (no WebView2 Runtime; results in
`dist\sandbox-results\20261204-001516`), and with Microsoft's runtime installed first (`-InstallWebView2`; results
in `dist\sandbox-results\20261204-002120`). They found R-13 and R-14. Runs 3 and 4 repeat them on the final build
(package `D477204E…7867`; results in `dist\sandbox-results\20261204-072245` and `20261204-072833`).

**Run 1: no WebView2 Runtime**

| | |
|---|---|
| System | Windows 10 Enterprise 10.0.19041 (Sandbox base image): no .NET, no Chromium-based Edge, **no WebView2 Runtime** (its registry entry, version 141, is inherited from the host, but the program files are absent) |
| `install.ps1` | exit code 0; checksums verified; "not digitally signed" warning shown; Start menu shortcut created |
| First start | after 0.6 s: "Armchro needs the Microsoft Edge WebView2 Runtime, which is not installed on this PC. Open Microsoft's download page now?" — **No** → exit code 2 |
| Second start | the same message after 1 s, exit code 2 (nothing left over from the first start) |
| `uninstall.ps1 -RemoveUserData` | exit code 0; program folder, user data, shortcuts and the Apps & features entry removed; nothing left |

**Run 2: with the WebView2 Runtime**

| | |
|---|---|
| Runtime | `MicrosoftEdgeWebview2Setup.exe` downloaded from `go.microsoft.com/fwlink/p/?LinkId=2124703` inside the sandbox; signature valid (Microsoft Corporation); installed WebView2 Runtime **158.0.4370.61** (newer than the 150 used for all other tests) |
| `install.ps1` | exit code 0, as in run 1 |
| First start (`https://example.com/`) | window after 3.6 s; page loaded (+6.4 s, with the built-in lists while the full lists downloaded, as the first-run notice says); EasyList, EasyPrivacy, URLhaus and phishing lists downloaded and active after ~8 s (299,413 blocking and 24,177 element-hiding rules); closed normally, exit code 0 |
| Second start (no address) | tab restored (example.com); first navigation released after the full lists (+2.6 s); exit code 0 |
| Armchro's log | no errors; no test automation channel |
| `uninstall.ps1 -RemoveUserData` | exit code 0; nothing left |

**Finding R-14 (Low, fixed):** the first-run notice ("Downloading the ad, tracker and dangerous-site lists for the
first time. Until they are ready, only … protect you") stayed on screen after the lists were active (still shown
60 s after the start; the lists were ready after ~8 s). Now closed once the lists are active; see the package
first-run check under [Passed](#passed).

**Finding R-13 (Medium, usability, fixed):** on a PC without the WebView2 Runtime the installer reported success
without a warning, and the user learned only at the first start that Armchro cannot run. `install.ps1` already
had a warning, but it checked only the registry, and the Sandbox lists version 141 without its files. Now it
checks the files.

**Run 3: final build, no WebView2 Runtime**

| | |
|---|---|
| System | as run 1 (registry lists 141.0.3537.71, files missing) |
| `install.ps1` | exit code 0; ends with "WARNING: Armchro cannot start yet. It needs the Microsoft Edge WebView2 Runtime, and Windows lists version 141.0.3537.71, but its files are missing. Install the Evergreen Runtime from Microsoft (https://developer.microsoft.com/microsoft-edge/webview2/), then start Armchro. …" — **R-13 fixed** |
| First and second start | the runtime message after 1.1 s and 0.5 s; **No** → exit code 2 both times |
| `uninstall.ps1 -RemoveUserData` | exit code 0; nothing left |

**Run 4: final build, with the WebView2 Runtime**

| | |
|---|---|
| Runtime | bootstrapper downloaded again from `go.microsoft.com/fwlink/p/?LinkId=2124703` inside the sandbox (user approved); signature valid (Microsoft Corporation); WebView2 Runtime **158.0.4370.61** installed |
| `install.ps1` | exit code 0; it ran before the runtime was installed and correctly ended with "Armchro cannot start yet" |
| First start (`https://example.com/`) | window after 1.6 s; page loaded at +4.7 s (built-in lists while the full lists downloaded, as the notice says); EasyList, EasyPrivacy, URLhaus and phishing lists downloaded; logged "First download finished; the full filter lists are active (299774 network rules)" at +8.2 s; screenshot 60 s after the start: page shown, **no notice left** — **R-14 fixed**; closed normally, exit code 0 |
| Second start (no address) | window after 3 s; tab restored (example.com, "Example Domain - Armchro"); full lists loaded from disk at +3.4 s, page at +5.9 s; exit code 0 |
| Armchro's log | no errors; no test automation channel |
| `uninstall.ps1 -RemoveUserData` | exit code 0; nothing left |

Test-script defects found and fixed while running it (not Armchro defects): the runtime was detected from the
registry alone; the second start was never launched (empty argument list); the message box was looked for
through UI Automation, which did not find it inside the sandbox (now Win32 window enumeration). Two earlier runs
(`20261204-000404`, `20261204-000940`) are therefore not counted.

## Untested areas

- **Other clean systems.** The clean-Windows test ran on one image (Windows Sandbox, Windows 10 19041; see
  [Clean-Windows test](#clean-windows-test-windows-sandbox)). Windows 11, other Windows 10 versions, 32-bit or ARM
  PCs, and PCs with restrictive policies were not tested. Downloads, profiles, private windows and the other
  features were not exercised on the clean system (only page loading, filter lists and session restore).
- **A real WebView2 Runtime update** (old → new runtime while Armchro runs, or between runs). Only one runtime
  version is installed; downloading a fixed-version runtime was not done. The update notice (R-10) is untested.
- ~~A real missing runtime.~~ Now tested on a clean Windows without the runtime (Windows Sandbox), in addition
  to the simulation in the end-to-end tests.
- **Real screen readers** (Narrator, NVDA, JAWS). Names were verified through WPF's UI Automation peers, which
  is what screen readers receive, but no screen reader was run.
- **Secondary windows** (Settings, Library, Security center, Performance manager, dialogs) were not audited for
  accessibility; only the main window and its pop-ups were.
- **SmartScreen "Report this file as safe"**, and SmartScreen verdicts for real malware (only unknown programs
  and the EICAR test file were used).
- **Crash of the WebView2 GPU/utility processes beyond one kill**, renderer out-of-memory, and power loss
  during writes (atomic writes are in place but were not tested by cutting power).
- Earlier untested items still apply: real Google sign-in, code signing, HiDPI/multi-monitor layouts, Windows 11.

## Known limitations

See [ROADMAP.md](ROADMAP.md#known-limitations). In short: typed text is lost when a page's process or the
engine dies (tabs are kept and the user is told); a page that does not answer within two seconds is treated
as possibly holding typed text; tabs are not Tab stops and the tab strip is a list, not a tab control, for
screen readers; an engine update takes effect after a restart; 0.2.0 ignores a pending profile deletion after a
rollback; a damaged `profiles.json` hides the other profiles until repaired; the release is unsigned.

## Security issues still open

No open issue of critical or high severity is known. Open or accepted:

| Issue | Severity | Notes |
|---|---|---|
| Release is not code signed | Medium (distribution) | Users must verify the SHA-256; a modified download can only be detected that way. The installer refuses broken signatures and signed→unsigned replacement. |
| No automatic application updates | Medium | Security fixes in Armchro itself reach users only by a manual reinstall. Engine (WebView2) fixes arrive through Windows/Edge updates and take effect after an Armchro restart. |
| The first undrawn-SmartScreen-panel state is not fully explained | Low | Review recovers from it (R-5); the trigger was not reproduced on demand. |
| Pending profile deletion is ignored by 0.2.0 after a rollback | Low | The profile's data stays readable in 0.2.0 until 0.3.0 runs again. |
| Tested on one clean system only; not with a runtime update or a screen reader | n/a | See Untested areas. |

## Tested and untested protections

| Protection | Tested in 0.3.0 | How |
|---|---|---|
| Profile isolation (cookies, storage, workers, permissions, HTTP auth, suggestions) | Yes | E2E, previous round |
| Profile deletion incl. locked files, interruption, damaged lists, links | Yes | E2E + unit, this phase |
| Ad/tracker/malware blocking for pages, iframes, workers, service workers; after an engine restart | Yes | E2E |
| Filter-list update validation (truncated, HTML, binary, hostile rules) | Yes | unit + E2E |
| Dangerous-file detection (~130 cases), Mark of the Web, antivirus block reporting | Yes | E2E matrix |
| SmartScreen Keep/Delete left to the user | Yes | E2E + manual |
| Typed-text protection (close, unload, exit, frozen pages) | Yes | E2E |
| Crash recovery (page process, browser process, GPU process, repeated failures) | Yes | E2E |
| Missing runtime (Armchro and the installer) | Yes | E2E (empty runtime folder; installer with throw-away registry entries) + Windows Sandbox (runs 1, 3 and 4) |
| Credential stripping from stored addresses | Yes | unit + E2E |
| Installer integrity, signature rules, rollback, uninstall reporting | Yes (sandboxed) | E2E |
| Upgrade 0.2.0 → 0.3.0 and rollback, data kept | Yes | E2E |
| Portable copy independence | Yes | E2E |
| Release contains no test automation channel | Yes | build check |
| Code signing | **No** | no certificate |
| Clean-system install and uninstall | Yes | Windows Sandbox (Windows 10 19041), with and without the WebView2 Runtime |
| Browsing on a clean system | Yes, one system | Windows Sandbox with WebView2 Runtime 158; example.com, filter-list download, session restore (run 4, final build; run 2, previous build) |
| WebView2 Runtime update | **No** | single runtime version |
| Screen reader use | **No** | UI Automation names only |
| Google account sign-in | **No** | no test account |

## Exact code changes

- This phase: [changes-0.3.0-readiness.diff](changes-0.3.0-readiness.diff) (28 files under `src\` and `tools\`, including the two clean-Windows fixes).
- Whole release: [changes-0.2.0-to-0.3.0.diff](changes-0.2.0-to-0.3.0.diff) (56 files).
- New tests: `tests\Armchro.E2E\CrashRecoveryTests.cs`, `ProfileCleanupTests.cs`, `AccessibilityTests.cs`,
  `DataCompatibilityTests.cs`, the Review test in `DownloadSecurityTests.cs`, `InstallerTests.MissingBrowserEngineIsReported`,
  `AdBlockingTests.FirstRunDownloadFailureIsReportedAndClearedByALaterDownload`, the `ManualSession.cs` harness;
  new unit tests in `tests\Armchro.Tests\ProfileTests.cs`.
