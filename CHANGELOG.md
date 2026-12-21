# Version history

## Unreleased

- **Code signing prepared (not in place yet):** applying for free code signing at the SignPath Foundation. The
  [code signing policy](docs/CODE_SIGNING.md) says who may sign what. The GitHub "Release build" workflow now works
  (it never got past the program step: Chocolatey has no Inno Setup 7; it now takes Inno Setup 7.1.1 from its
  official release, checked by SHA-256), checks signatures and metadata, and keeps signing requests to `main`.
  `tools\build-release.ps1 -ProgramDir` packages the program that workflow built, for signed releases.
- Every Windows file now says product name "Armkro" (was "Armkro Browser" in Armkro.exe), and the installer carries
  the program's product version. File and assembly versions follow the version again: 0.6.1 still said 0.6.0.0, so
  Settings, About showed 0.6.0.
- Privacy documentation: from 0.6.1 the update check reads GitHub without an account; `gh` is only a fallback.

## 0.6.1 - Security review fixes; YouTube plays on Android (Windows and Android)

Fixes from the security review of 2026-12-21 (Windows app, Core, Android, update mechanism, release workflow).

- **Fixed: a web page could freeze Armkro.** One request with a long, repetitive address made a single filter check take
  seconds to minutes (measured with the 2026-12-04 lists: 20 KB of `u=https://plausible.io/a&` 194 s, 32 KB of
  `224/` 11.9 s); on Windows that froze every window. Wildcard rules that must end at the end of the address are now
  checked in one pass, and each group of rules is checked once per request instead of once per repetition: the same
  addresses take 1 to 4 ms. The 72,000-request corpus gives exactly the same result for every request (blocked or
  not, rule, category, exception) and takes the same time. Addresses over 8 KB are checked on a worker thread on
  Windows, so even a 1 MB address (still about 6 s) no longer blocks the windows; the request waits for the answer.
- **Fixed (Android): YouTube videos stayed grey or stalled, and some sites' third-party calls failed.** Android does
  not say what kind of request something is, and the app's guess counted every address without a file extension as a
  possible "ping", so EasyPrivacy's `*$ping,third-party` blocked them all, YouTube's video data included. A request
  now counts as a ping only when it is one (it carries `Ping-To`/`Ping-From`). Tested on a Redmi 13 with a
  diagnostic build: videos play; doubleclick, YouTube's qoe and ptracking calls stay blocked.
- **Downloads:** a finished file can no longer be opened while it is still being checked (Mark of the Web, the
  disguise check, Microsoft Defender), and checks cut short by closing Armkro run again at the next start. An error
  while a download starts now stops it instead of letting it continue unchecked. Defender's "found and removed" is
  no longer shown as clean (its exit code is 0 in both cases; the threat count it prints now decides).
- **Privacy:** the page-visible name of the typed-text counter no longer contains a random part that was the same in
  every profile and private window (a tracker could link them). Site permissions are never stored inside the browser
  engine any more, and "Reset all permissions" / clearing browsing data also clears what older versions stored there
  (a site set to Allow could keep the camera after a reset). When the last private window of a profile closes, its
  downloads and blocked-request list are forgotten.
- **Address bar:** `user:password@host` typed without `https://` opens the address instead of sending it,
  password included, to the search engine. A plain `name@example.com` is still a search.
- **Android:** the "Continue to the site anyway" link of the dangerous-site page works once, only for that address and
  only after a tap. A download address on a dangerous-site list is refused.
- **Updates (Windows):** Armkro now reads the releases of github.com/arme-arme/Armkro over HTTPS, so no GitHub program
  or account is needed once that repository is public; while it is private, a signed-in `gh` is used as before. The
  signature check is unchanged.
- **Security log:** critical entries (a warning you clicked through, a threat found) are kept when the log is trimmed,
  so a page that causes thousands of certificate errors cannot push them out. "Show in folder" starts Explorer by its
  full path.
- **Release workflow:** actions are pinned to commit hashes and release builds run only from main.
- Known and not changed: Android's download manager repeats the page's cookies on redirects (the download address is
  checked, the cookie behaviour is Android's); the data-folder link is made with `cmd /c mklink`.

## 0.6.0 - Armchro is now Armkro (Windows)

- **New name: Armkro.** The window, the program (`Armkro.exe`), the internal pages (`armkro://settings` and so on), the
  code and the GitHub repositories (Armkro-browser, Armkro-archive) carry the new name. Nothing else changes: same
  blocking, same profiles, same data. Older entries below keep the old name, as it was then.
- **Your data moves by itself.** On the first start, `%LOCALAPPDATA%\Armchro` is renamed to `%LOCALAPPDATA%\Armkro` (a
  rename on the same disk, nothing is copied) and a link is left at the old place, so a version from before the rename
  (for example after "Go back to the previous version") still finds the same tabs, bookmarks, profiles and settings.
  If an Armchro window is still open, Armkro asks you to close it first, so that the two never use the same data.
- Tabs and recently closed tabs saved under the old name open the same internal pages; `armchro://` addresses still
  work. The "Start Armkro when I sign in to Windows" entry moves to the new name and program.
- Automatic updates now read `armkro-win-x64.update.json` from the Armkro-browser releases, signed with the same update
  key as before. An installed 0.5.2 does not see this release (it looks for the old file name), so the switch from 0.5.2
  to 0.6.0 is installed by hand once.
- Android: not rebuilt in this version. When it is, the app keeps its package id (`com.armchro.browser`), which nobody
  sees, so phones update it in place instead of installing a second app.
- Tests: 367/367 unit tests, including the new rename tests (data folder renamed with everything in it, a link left
  behind, a folder in use left alone, old addresses and old saved sessions).


## 0.5.2 - YouTube "Experiencing interruptions?" (Windows)

- **Fixed: "Experiencing interruptions?" before YouTube videos.** It is YouTube's answer to removed ads: its streaming
  server holds the video back for about as long as the ad would have run, and the player shows that message (both are
  in YouTube's own player code; uBlock Origin and Brave fight the same thing in December 2026). Armchro's YouTube script
  now hides the message, and when it comes while the player has no video data at all, loads the video again and asks
  YouTube for a playback without an ad slot (four request variants from uBlock Origin's current YouTube filters, tried in
  turn). The variant that works stays in use for the next videos of the same page. Blocking is not weakened: the ad
  fields are still removed and nothing changes before such a stall. Details in PRIVACY_AND_SECURITY.md.
- Tested (headless browser, signed out, real YouTube, the stall simulated by holding back the video data and showing
  YouTube's own message): the message is hidden, the reload sends the first variant, a variant that makes the video
  unavailable is replaced by the next, and the responses contain no ads. Not reproducible signed out: YouTube's real
  hold-back, which it seems to show to some signed-in accounts only, so the fix is confirmed only once it is used on
  such an account. Playlists keep their place: there the reload happens only for a variant that made the video
  unavailable. Android has the same script but this part is limited to www.youtube.com (the phone uses m.youtube.com).
- New tool `tools/youtube-check.mjs`: headless (no window) check of the YouTube script in Edge or Chrome.

## 0.5.1 - Updated libraries (Windows)

- **Libraries:** WebView2 SDK 1.0.4370.26 → 1.0.4402.50 and Microsoft.Data.Sqlite 11.0.0 → 11.0.1. All packages are signed
  and have no known vulnerabilities (checked 2026-12-20). The browser engine itself (the WebView2 Runtime) is separate
  and is updated by Microsoft, not by this version.
- Tests and CI only: System.Management 11.0.1, Microsoft.NET.Test.Sdk 18.13.0, coverlet.collector 10.1.1,
  actions/checkout 7, actions/setup-dotnet 6.
- Tests: 350/350 unit and 56/56 end-to-end; every sampled ad, tracker, malware and phishing address was blocked in the
  running app. Startup against 0.5.0 (three alternating rounds on the 2-core laptop, medians): window 1234 → 1173 ms on a
  normal start and 1322 → 1286 ms on a first start, memory 65 MB in both; no cost, and no gain claimed.
- Not tested: Windows Sandbox, and the Android app with the new SQLite library (it was not rebuilt).
- Fixed: the benchmark tool did not compile since 0.5.0.

## 0.5.0 - Automatic updates, tab groups, vertical tabs (Windows)

Contains everything listed under 0.4.1 below, which was never released for Windows.

- **Armchro updates itself.** It looks for a new version every six hours, downloads it in the background and installs it
  when Armchro closes; "Restart now" does it at once and opens the same windows and tabs again. Settings → About shows the
  state, checks on request, and can turn it off.
  - Only builds whose description is signed with Armchro's update key (ECDSA P-256) are accepted, and only if the package
    and the program in it match the SHA-256 in that description. Checked after the download, before closing and once more
    before the program is replaced. An older build is never installed. Microsoft Defender scans the program too.
  - The releases stay private: Armchro reads them through the GitHub program (`gh`) signed in on the PC and never sees the
    access token. Without `gh`, Settings says so and nothing else changes.
  - Before each update the running version and the browsing data (without caches) are copied. "Go back to the previous
    version" restores the program, and the data too if asked for. An update that fails to start twice is undone by itself.
  - The data copy is deleted after two weeks, and at once when browsing data is cleared or a profile is deleted.
  - Not covered: the program is still not code-signed, so this protects the update path, not a PC where another program
    already runs as you.
- **Tab groups.** Named, coloured groups of tabs that fold up with a click, can be dragged as a whole and come back after a
  restart. Links opened in a new tab stay in the group. Ctrl+Shift+Page Up/Down moves the current tab into and out of groups.
- **Vertical tabs, finished.** The list on the side (available before in Settings) now shrinks to icons, can be made wider by
  dragging its edge, shows tab groups, and is one shortcut away (Ctrl+Shift+comma, the menu, or a right-click on a tab).
- Changed: a pinned tab can no longer be dragged among normal tabs or the other way round (pin or unpin it instead).
- Tests: 350/350 unit and 56/56 end-to-end. The end-to-end tests replace one real build by another, go back, and check
  that a build that cannot start is undone and that a changed or wrongly signed update is refused.
- Startup against the installed 0.4.1 build (three alternating rounds on the 2-core laptop, 2026-12-20, medians): window
  1157 → 1190 ms on a normal start and 1316 → 1254 ms on a first start, memory 65 MB in both. The differences are within
  the spread of single runs.
- Not tested: Windows Sandbox (no longer installed on the PC), and dragging tabs and groups with a real mouse (the code
  behind a drop is tested).

## 0.4.1 (in progress) - Windows performance: the first start

Not released. Goal: remove 0.4.0's one regression (the window appeared about 10% later on the first start of a new
data folder and after an update, when the filter lists have to be parsed) without giving up any 0.4.0 improvement,
security or filtering. Details and every measurement: [docs/PERFORMANCE_0.4.1.md](docs/PERFORMANCE_0.4.1.md).

- **One click turns blocking off for a site (Windows).** A power button in the address bar, left of the shield, turns ad and
  tracker blocking off for the current site and reloads the page; it then shows "Off" in the warning colour, and a second
  click turns blocking back on. It is remembered per site (with its subdomains) and per profile. The checkbox in the
  shield panel did the same in two clicks and is still there.
  - Protection from dangerous sites does not change: end-to-end tested that, with blocking off, a listed malicious host is
    still never contacted and opening it still shows the warning page.
  - **Fixed: a site switched off in a private window was written to the settings file.** It is now kept in memory, applies
    to private windows only, and is forgotten when the last one closes.
  - **Fixed: switching reloaded the page even when it held typed text.** Armchro now leaves the page alone and offers a
    Reload button instead.
  - The engine's own tracking prevention (Settings) can only be set for all sites, so it stays on where blocking is off.
  - Checked by hand on youtube.com: the built-in ad script is gone on the first reload after switching off and back on
    the first reload after switching on.
  - Tests: 322/322 unit and 50/50 end-to-end (the full suite, on this code). Startup against the build before it (three
    alternating rounds on the 2-core laptop, 2026-12-19): window 1241 → 1190 ms on a normal start and 1354 → 1317 ms on a
    first start, memory 65 MB in both. No cost; the small differences are not claimed as a gain.
- **"Who's using Armchro?" (Windows).** The plain startup list is now a window with a card per profile: open, add, edit,
  delete, and a "Show on startup" switch. It is also in the profile menu. Profiles can have a picture: any image Windows
  can read, saved as a 256-pixel square without the photo's location or camera data, inside the profile's own folder.
  - It turns itself on when a second profile is added. Links opened from another program skip it.
  - Starting Armchro again while the picker is open brings it to the front, and a link waits for the choice (closing the picker
    opens it in the last used profile). Before, the
    second start could not reach the first one and would have run on the same data folder.
  - Closing the picker without a choice no longer forgets that Armchro had crashed before, so the tabs are still restored.
  - End-to-end tested: a lasting sign-in cookie is still there after restarts and is not visible in another profile.
  - Startup with the picker off, against the build before it (three rounds each on the 2-core laptop, 2026-12-19): window
    1188 → 1166 ms on a normal start and 1315 → 1277 ms on a first start, memory 66 → 65 MB. No cost; the small
    differences are not claimed as a gain.
  - End-to-end suite before the last three fixes: 45 of 47. The download panel test passed twice when rerun alone; the
    known older one (address typed while the first tab is created) failed 1 of 3 reruns. After the fixes only the picker
    tests and one deletion test were rerun (all pass), not the whole suite.
- **Fixed: a window closed before its first page existed** showed an error and stayed open.
- **Filter lists parsed with a quarter of the memory.** Without a compiled cache, the four default lists are now read
  in blocks into one reused buffer, and plain host and host+path rules go straight into the compact stores without a
  string per line or a rule object. 382 → 98 MB allocated, 254 → 62 ms of garbage-collection pauses, about half the
  time. The engine is byte for byte the same as before (every rule, index and counter, checked on the real lists).
- **Compiled cache read as a stream:** a normal start allocates 46 MB instead of 81 MB (no 19 MB array for the file,
  no 20 MB of list text read whole for the cache key). After an update, an outdated cache is recognized from its
  header without reading the rest. Its integrity check is unchanged: nothing is used unless the SHA-256 of the whole
  file matches.
- **Settings, profiles and sessions read without run-time code generation:** build-time JSON metadata instead of
  System.Text.Json's reflection. Before the window appears, 394 methods are compiled at run time instead of 1,286.
  The files are read and written exactly as before.
- **0.4.0's first-start regression is gone (measured, three alternating rounds against 0.4.0 on the 2-core
  laptop, 2026-12-18).** Window visible on the first start of a new data folder 1579 → 1304 ms (−17%), and on the
  first start after an update 1580 → 1188 ms (−25%); the first start is now within 2% of a normal start (1286 ms),
  where 0.4.0 needed 22% more. First page after an update 3161 → 2252 ms (−29%). GC pauses until the window shows
  252 → 73 ms. Normal starts, memory, CPU, sleeping tabs and the low-memory policy: unchanged within run-to-run
  noise; a few single scenario values moved both ways (for example waking a sleeping tab 44 → 57 ms), see the report.
  **Not run:** the 3 GB Windows Sandbox run (Windows Sandbox is no longer installed on the PC).
- **Tests:** 312/312 unit tests and 44/44 end-to-end tests on the final code; the end-to-end test that had been
  disturbed by the sandbox window passes alone. One older end-to-end test (an address typed while the very first tab
  is being created) fails about 1 run in 3 on this code and on the unchanged 0.4.1 build alike; not fixed yet.
- **YouTube video ads blocked (Windows and Android).** They got through before: YouTube streams them from the same
  servers as the video and the filter lists stop them with scriptlets, which Armchro skips. A fixed, built-in script now
  runs only on YouTube's own hosts, removes the ad fields (`adPlacements`, `adSlots`, `playerAds`) from the player data
  and hurries past any ad that still starts (presses Skip, plays it muted at 16x, then restores speed and sound). On only
  while ad blocking is on. Tested in the Windows app on real YouTube (first version): the unchanged build played a
  pre-roll ad on the first test video, the new one played the same videos and four in-page video changes with no ad and
  no anti-adblock message.
  - Android: the same script, registered as a document-start script limited to YouTube's HTTPS origins
    (androidx.webkit `AddDocumentStartJavaScript`; new dependency `Xamarin.AndroidX.WebKit`). WebView versions
    without that feature get it when a YouTube page starts loading (top frame only). Not yet tested on a phone.
  - Fixed after a code review (both platforms): the fallback no longer seeks to the end of the video, which skipped
    the real video when an ad is stitched into the same stream; and pausing blocking now follows the site of the page
    in the tab, as network blocking does, not the site of the frame (a YouTube video embedded in a paused site is left
    alone; one embedded elsewhere is cleaned even if youtube.com is paused). Checked with unit tests and a Node.js run
    of the script against simulated pages, not yet clicked through in the app.
- **Security (Windows): "Continue to the site" on the dangerous-site warning only works for the address Armchro
  blocked in that tab.** Before, a web page could open its own copy of the warning page (or a server could redirect a
  navigation started from the new tab page to the internal action address) and switch the malicious-site protection
  off for any address after one click. Internal actions are no longer accepted during a redirect.
- **Security fixes from the code review of 2026-12-18** (unit and end-to-end tested on Windows):
  - Armchro's own pages (new tab page, warning page) get a secret per tab in the address fragment, and actions
    without it are ignored; web pages can no longer open them or drive them. Before, any page could show its own
    text on the warning page under "armchro://warning" (reproduced on the old build by the new end-to-end test). The
    reported attack of an opener pressing "Continue" in its pop-up did not reproduce on the old build, so for that
    one the secret is defence in depth.
  - A dangerous-site block can only be undone by an exception from a dangerous-site list. Before, an EasyList
    exception (`@@||cloud.google.com^$~third-party`) let listed phishing URLs on storage.cloud.google.com through.
  - Addresses with a dot after the host (`https://phish.example./`) or an IPv4-mapped IPv6 address are also checked
    as the plain host; before they got past every list. The address as written is still checked, so no block is lost.
  - List lines that would switch filtering off everywhere (`@@|https://$document`, `@@||com^$all`, `@@ttp`) or, in a
    dangerous-site list, block unrelated sites (`ht`, `com`) are refused. The real lists of 2026-12-04 build exactly
    the same 299,848 rules as before and block the same 30,391 of 72,000 test requests; matching takes about the same
    time (2.5–3.0 µs per request, within noise).
  - Restoring a settings backup lists every protection it would weaken (dangerous-site blocking, Defender scan,
    Mark-of-the-Web, tracking prevention, search engine, download folder, paused sites, own filter rules, ...) and
    keeps the current values unless the user chooses to apply them; a backup can no longer point the background image
    at a file outside the profile.
- **Fixed: pop-ups opened by pages** (`window.open`, links with `target=_blank`) showed the new tab page instead of the
  page they were opened for: the new tab was activated before its engine existed.
- **Android build fixed:** the YouTube script's handle type is `IScriptHandler` in the .NET binding (the PR did not
  compile). APK 0.4.1+src.76629c10e4e9 built and signed; not yet installed on the phone.
- **Security (Android): no device-to-device transfer of browsing data** on Android 12+ (`dataExtractionRules`
  exclude everything; `allowBackup="false"` alone no longer covers it). Built into the APK; **not yet tested on a phone.**
- Repository: GPLv3 license (`LICENSE`, `THIRD-PARTY-NOTICES.md`), `SECURITY.md`, a safety section in the README, Dependabot and a CI build for pull requests; personal
  paths removed from benchmark files; `.gitignore` covers more key and secret files.
- Investigated and not changed, with the measurements in the report: the main window's XAML (later windows take
  9–24 ms, so its ~520 ms on startup is one-time framework initialization; making hidden parts lazy measured no
  gain), the GPU process's memory per open tab (held by Chromium for every live web view; no WebView2 API releases
  it; no leaked views), and the interface thread's CPU while pages load (0.4.0's 8.0% → 10.9% was noise: 16
  repetitions per build give the same median, 9.2% and 9.0%).

## 0.4.0 (2026-12-04) - Android first

0.4.0 comes out for Android first, as a test release to install yourself (`Armchro-0.4.0-android.apk`, not on
Google Play). There is no Windows 0.4.0 package yet: 0.3.0 (build `0.3.0+src.b680a575152a`, sources in
`dist\Armchro-0.3.0-source-b680a575152a.zip`) is still the current Windows release. The theme changes below are
in the Windows source code, but the Windows app has not been released or re-tested in Windows Sandbox with them.

### Performance (Windows)

In the Windows source code; not yet in a Windows release. The released Android APK was built before this work, so
it does not contain the faster engine either (`Armchro.Core` is shared; a new Android build would include it). Every item was measured against 0.3.0 under identical
conditions, in three alternating rounds per version on one 2-core PC (details and all numbers:
[docs/PERFORMANCE_0.4.0.md](docs/PERFORMANCE_0.4.0.md)).

- **Ad blocker about 8× faster per request** (23.1 → 2.7 µs on 72,000 test requests, every result identical to
  0.3.0). Malware rules for a site path (most of URLhaus: 68,000 under raw.githubusercontent.com alone) are now found
  by binary search instead of being compared one by one, and host rules are stored compactly. The engine uses 28.9 MB
  instead of 53 MB.
- **Faster start:** the compiled ad-blocking engine is kept on disk (`FilterLists\engine.cache`, about 19 MB) and
  loaded in about 0.2 s instead of parsing 20 MB of list text at every start. The cache is used only when it exactly
  matches the lists and this version of Armchro, and it is rebuilt automatically otherwise. It is written after the
  new engine is in use, so pages never wait for it. Window visible 1,429 → 1,266 ms (warm start) and 1,639 →
  1,371 ms (5 restored tabs); first page 2,502 → 2,335 ms.
- **Less memory:** after startup, free memory is returned to Windows. Armchro.exe uses about 65–78 MB instead of
  about 100–112 MB; the whole process tree uses 2–7% less with 1, 5 and 10 tabs.
- **Less CPU:** Armchro.exe needs 69% less CPU while switching tabs, 26% less during a download, 10% less while pages
  load and 69% less when idle. The .NET runtime no longer compiles hot code twice in the background (`TieredPGO`
  off).
- **Known regression:** on the first start of a new data folder, and on the first start after an Armchro update,
  the lists still have to be parsed while the window is built, and the window appears about 10% later than in 0.3.0
  (1,534 → 1,689 ms). The first page is not later. Two fixes were measured and rejected; see the performance report.
- Checked: all 239 unit tests and 41 end-to-end tests pass; the four protection lists block every sampled address in
  the running app, on a first start and with the compiled cache; profile isolation, SmartScreen and hardware
  acceleration for web pages are unchanged.
- New diagnostics: the log records garbage collections, allocations and JIT work at the startup milestones, and the
  benchmark harness `tests/Armchro.Perf` (`tools\perf-bench.ps1`, `tools\perf-merge.ps1`, `tools\perf-compare.ps1`)
  measures startup, 1, 5 and 10 tabs, two profiles, sleeping and unloaded tabs, low memory, tab churn, 30 minutes
  idle, a one-hour browsing session and the four protection lists in the running app.

### Fixed

- An address entered while a new tab's page was still being created (right after startup or Ctrl+T) was lost and
  the new tab page opened instead. Found by the benchmarks; covered by a new end-to-end test.

### Android (new)

- **Armchro for Android** (`src/Armchro.Android`, .NET 10 for Android, Android 7.0 or newer). It shares
  `Armchro.Core` with the Windows app. Pages are shown by Android System WebView.
- Tabs, address bar with search and suggestions from history and bookmarks, start page, find in page,
  desktop site, share, full-screen video, file uploads, downloads through Android's download manager, open
  tabs restored after a restart, and Armchro can be the default browser.
- The same ad, tracker and dangerous-site blocking as on Windows (EasyList, EasyPrivacy, URLhaus, Phishing URL
  Blocklist, built-in lists), a per-site switch, hiding of empty ad boxes, and optional blocking of third-party
  cookies.
- All 12 themes, including the neon themes and the new tab look (see-through or invisible tabs, neon glow).
- Safety: certificate errors are never bypassed; links to other apps need a tap and a confirmation; app
  installer downloads show a warning; sites get no camera, microphone or location access; history is not
  included in Android cloud backups.
- What's missing compared to Windows, and how the blocker differs: [docs/ANDROID.md](docs/ANDROID.md).
- `Armchro.Core` now also targets plain `net10.0`, so the Android app can use it. The Windows app still uses the
  `net10.0-windows` build.
- `tools/build-android.ps1` builds, signs and checks the APK (one file for 64-bit ARM, 32-bit ARM and x86_64).

### Themes

- **See-through and invisible tabs.** Every theme has a tab background opacity, from solid (100 %) through
  see-through to invisible (0 %): set it in Settings → Appearance → Tab look, or in the theme editor (slider, or
  the Solid / See-through / Invisible buttons). Below solid, the active tab is underlined in the accent colour
  (a bar on the left for vertical tabs), so it stays recognisable without a background.
- **Neon glow.** Optional accent-coloured glow and title on the active tab.
- **Frame gradient.** Custom themes can paint the window frame as a gradient between two colours.
- **Four neon themes:** Neon Night (cyan), Synthwave (hot pink, invisible tabs), Toxic Lime and Neon Sunset
  (orange). Their text, secondary text, accent title and accent buttons meet WCAG AA contrast (4.5:1), checked
  by a unit test.
- **Neon accents** in the theme editor: eight one-click accent colours (the text colour on the accent is
  picked automatically for contrast).
- Themes exported by 0.3.0 and earlier still import (solid tabs, no glow, plain frame). Themes that use the new
  options can be imported by 0.3.0 too, which ignores the options it does not know.

## 0.3.0 (2026-12-03) - security and reliability

No new features. Every item below was found by the new end-to-end test suite (`tests/Armchro.E2E`) or by
code review, reproduced, fixed and covered by a regression test. Details, severities and root causes:
[docs/SECURITY_TESTING_0.3.0.md](docs/SECURITY_TESTING_0.3.0.md); exact code changes:
[docs/changes-0.2.0-to-0.3.0.diff](docs/changes-0.2.0-to-0.3.0.diff).

### Security and privacy
- Ad, tracker and dangerous-site blocking now also covers requests from cross-site iframes, shared workers and
  service workers (they bypassed the blocker completely).
- Restored tabs no longer load before the full filter lists (including the malware and phishing lists) are
  active; on a slow PC they loaded after 3 s with only the small built-in lists.
- On the very first start the filter lists are downloaded immediately (not after 20 s), and Armchro says that
  until then only SmartScreen and its small built-in lists protect you.
- Passwords in addresses (`https://user:password@host/`) are no longer stored in history, session files,
  bookmarks, downloads, security events or shown in the address bar.
- Search suggestions (opt-in) use a separate, cookie-less connection per profile; a suggestion server could
  previously link profiles through a shared cookie jar.
- Download protection: about 35 more risky types (`.website`, `.msu`, `.rdp`, `.jnlp`, `.ocx`,
  `.searchconnector-ms`, Access and PowerShell variants, ...), look-alike names (full-width letters, dot
  look-alikes, invisible characters), the server's MIME type, real program content behind a harmless name,
  and programs inside ZIP archives. Invisible and blank-looking characters (bidirectional controls, zero-width
  characters, Hangul fillers, braille blank) are shown as `_`, padding spaces are collapsed.
- A broken or hostile filter list can no longer block or unblock the whole web (`|http`, `$script`,
  `@@*$script` ...), and a failed, truncated, binary, HTML or oversized download never replaces the last good
  copy of a list.

### Reliability and data
- Unrecognised programs held by Microsoft Defender SmartScreen no longer stay "in progress" forever: the
  engine's download panel (where SmartScreen's Keep/Delete choice is made) opens for every file that can run
  code, and "Review" reopens it. Armchro never accepts SmartScreen's warning for the user.
- Downloads blocked by Microsoft Defender are shown as blocked (with the reason), not as failed.
- Typed text is never discarded silently: closing a tab, closing a window, exiting, or unloading a tab from the
  menu asks first when a page holds text you typed; automatic and memory-pressure unloading skip such tabs.
  Tabs using the camera or microphone, and tabs that played sound in the last 10 minutes, are not unloaded.
- Deleting a profile works (the database stayed open, the deletion failed, and the profile's data stayed on
  disk while it disappeared from the list). A profile whose files are still in use is kept and marked until
  the deletion completes at the next start. Cookies, cache and storage of a deleted profile that the engine
  left behind (measured: sometimes the whole folder) are removed by Armchro at the next start.
- A portable copy (`ARMCHRO_DATA_DIR`) runs independently instead of handing its addresses to another
  Armchro that uses different profiles.
- Sessions are saved even when a window reports no or infinite position values.

### Release-readiness fixes (found by the final reliability phase)
Details: [docs/RELEASE_READINESS_0.3.0.md](docs/RELEASE_READINESS_0.3.0.md); exact changes of this phase:
[docs/changes-0.3.0-readiness.diff](docs/changes-0.3.0-readiness.diff).
- After the browser engine's main process failed, recovery stopped half-way (a regression from the 0.3.0
  service-worker blocking change): some tabs kept a dead page, and an error box appeared every 30 seconds, which
  also blocked closing Armchro. Now every window keeps all its tabs, the visible page reloads, blocking works on the
  restarted engine, and the same error is never shown more than once.
- An engine that fails three times within a minute no longer restarts pages endlessly; Reload restarts it.
- A page that is not responding (or busy for more than two seconds) is no longer closed or unloaded without a
  question, because Armchro cannot check it for typed text.
- The crash panel says what happened (out of memory, process ended, engine could not start) and that typed text
  in that page could not be kept.
- SmartScreen "Review" works again when the download's tab is in the background, when that tab was closed, and
  after the engine claimed its panel was open without drawing it.
- Profile deletion is recorded before anything is removed, so an interrupted deletion finishes at the next start
  instead of leaving a half-deleted profile that can still be opened. The startup cleanup ignores invalid entries,
  never touches a profile that still exists, and removes links inside a deleted profile without following them.
- Accessibility: every toolbar button, download control and warning has a name for screen readers; toolbar
  buttons can be reached with Tab (a mouse click still leaves the focus in the page); a visible accent-coloured
  focus ring replaces the system's dotted line, which was invisible on dark themes; warnings are announced.
- A note says when a WebView2 Runtime update has been installed and needs a restart to take effect.
- Release builds carry a build identifier (`0.3.0+src.<source hash>`) and a release manifest
  (`RELEASE-MANIFEST.json`) that records, among other things, that the build is not digitally signed.
- Found by the clean-Windows test (Windows Sandbox): the first-run notice ("Downloading the … lists for the first
  time") stayed on screen after the lists were active. It now closes as soon as they are; a short confirmation
  replaces it and closes by itself. If lists could not be downloaded, a warning names them instead (or says that
  none could be downloaded), and it closes once a later attempt succeeds.

### Installation
- `install.ps1` verifies the files it installs against `SHA256SUMS.txt`, checks the digital signature (refuses broken
  signatures and replacing a signed installation with an unsigned one), refuses silent downgrades, installs
  through a verified copy and undoes itself on failure, and keeps the previous version for `-Rollback`.
- `install.ps1` ends by saying whether the WebView2 Runtime is present, checking its program files and not only its
  registry entry. Found by the clean-Windows test: Windows Sandbox (and a damaged installation) lists a runtime
  whose files are missing, so the old check said nothing and Armchro then could not start.
- `uninstall.ps1` removes everything synchronously, verifies it, lists what could not be removed and returns
  exit code 1 instead of reporting success; it never kills a running Armchro and only removes the "start with
  Windows" entry that belongs to this installation.
- Release builds are checked automatically to contain no test automation code (`tools/verify-release.ps1`).

## 0.2.0 (2026-12-03) - performance

Every change below was measured before and after on the development PC (Intel Core i7-7500U, 2 cores /
4 threads, Windows 10); see [docs/PERFORMANCE.md](docs/PERFORMANCE.md) for the numbers and method.

### Startup
- The interface (tabs, toolbar, panels) is drawn in software by default. Creating WPF's Direct3D device took
  ~0.8 s and ~55 MB on the test PC; web pages remain GPU-accelerated. Settings → Performance can switch the
  interface back to the GPU.
- Themes are applied as one swapped resource dictionary, and not at all when unchanged (before: ~45
  separate resource writes, each invalidating the whole visual tree).
- The full filter lists are parsed immediately on a low-priority thread (instead of after the window was
  idle), and the first page loads wait for them (at most 3 s; measured 0.1-0.4 s), so tabs opened at
  startup are fully filtered again.
- Filter-list parsing avoids regular expressions for common rule shapes and streams list files line by line.
- The database's full integrity scan runs only after an unclean shutdown or before the daily backup;
  unreadable databases are still detected and restored on every start.
- Window shown: +2.1-2.5 s → +1.4-1.5 s after launch (warm start, one tab).

### Memory
- One shared browser engine for all profiles, with a separate engine profile (cookies, storage, cache,
  sign-ins) per Armchro profile. Opening a second profile now costs ~66 MB and 1 process instead of
  ~233 MB and 6 processes. Isolation was verified: each profile's cookie store contains only its own cookies.
- Interface process: ~205 MB → ~100-110 MB (software rendering, streamed list parsing, smaller engine).
- Compact storage for host-plus-path rules (most of the malware list) and no duplicated rule text:
  filter engine ~100 MB → ~54 MB for ~298,000 rules.
- When Windows memory use reaches 85%, the least recently used background tab is unloaded (one per
  30 s check). Measured: sleeping tabs keep their memory; unloading 4 tabs freed ~500 MB.

### CPU
- A minimized window now hides its page from the engine. WebView2 kept rendering at full speed when the
  host window was minimized (animated test page: ~55% CPU visible and minimized); now 0% while minimized.
  Audio keeps playing.
- The session file is written only when tabs or windows actually changed.

### Tools
- `tools/process-report.ps1` (memory and CPU per engine process role), `tools/startup-time.ps1`, startup
  phase timing in the log, interface-process memory in the Performance manager.
- `tools/benchmark.ps1` overstated startup times: every 100 ms poll enumerated all Windows processes
  through WMI (~1 s each on the test PC). It now polls the launched process directly. Comma-separated
  `-Browsers` and `-Urls` now work with `powershell -File`.
- Chrome comparison (5 tabs, fresh profiles): Armchro 984 MB private memory (0.1.0: 1030 MB), Chrome 868 MB.

### Fixed
- File-name protection against right-to-left-override tricks in downloads had been corrupted by a text
  encoding conversion in 0.1.0 and did nothing; it now uses code points and has a unit test.
- Garbled separators ("Â·") and ellipses in download status texts and bookmark menus.

### Changed
- The engine's data folder moved from `Profiles\<id>\WebView2` to the shared `Engine` folder. 0.1.0 was
  never published, so there is nothing to migrate.

## 0.1.0 (2026-12-03) - first usable release (not published)

### Browser core
- Multiple tabs with favicons, loading indicator, audio indicator and mute, pinning, drag to reorder,
  middle-click to close, tab context menu (duplicate, sleep, unload, close others / to the right).
- Tabs on top or vertical tabs on the left or right.
- Address bar: URL or search detection, Google as default search engine, choice of Bing, DuckDuckGo,
  Brave Search, Ecosia, Startpage, Yahoo or custom engines; suggestions from local history and bookmarks;
  optional (off by default) engine suggestions; `armchro://` pages.
- Back / forward with history menus (right-click), reload, hard reload, stop, home (Google by default).
- Find on page, zoom, print, save page, full screen (F11 and HTML5 video), developer tools.
- Custom context menu entries: open link in new tab or private window, search selection, open image,
  bookmark page, view source.
- Pop-up blocker with per-site allow.
- Session restore and crash recovery; recently closed tabs; private windows.
- Single instance: launching Armchro again opens a window or the given URLs in the running instance.

### Profiles
- Independent profiles with separate engine data folders (cookies, storage, sign-ins), databases and
  settings. Create, edit (name, colour, icon), delete, switch, optional startup picker.

### Bookmarks, history, downloads
- Bookmarks bar, star button with quick edit, bookmark manager (folders, move, search, HTML import/export).
- History with search, deletion and "clear browsing data" by time range and data type.
- Download manager with progress, speed, pause/resume/cancel, open, show in folder.
- Warnings for files that can run code or disguise their type; Microsoft Defender scan of finished
  downloads; Mark of the Web.

### Customization
- 8 theme presets, custom theme editor with live preview, import/export, interface font and size,
  corner style, density, sidebar (bookmarks, history, downloads), toolbar buttons, web page colour scheme,
  customizable new tab page (search, clock, shortcuts, most visited, background image).

### Privacy and security
- Content blocker with Adblock Plus / EasyList syntax, hosts files and domain lists; built-in essentials
  lists; EasyList, EasyPrivacy, URLhaus and phishing lists enabled by default; custom rules; per-site pause;
  element hiding; automatic list updates.
- Dangerous-site interstitial with recorded bypass; WebView2 tracking prevention levels; Global Privacy
  Control; cookie manager; privacy dashboard with statistics.
- Security center with protection status, current-site certificate details, security event history and
  site permission management.

### Performance
- Sleeping tabs, automatic unloading, background memory priority, performance manager with measured memory
  and CPU per process and tab, hardware acceleration switch, start with Windows.
- Optional network monitor based on the DevTools protocol.

### Data and reliability
- SQLite per profile with WAL journaling, daily online backups (5 kept) and automatic restore of a damaged
  database; atomic JSON settings writes with recovery from damaged files; settings backup and restore (.zip);
  daily rotating log files.
