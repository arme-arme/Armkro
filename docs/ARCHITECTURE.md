# Architecture

Armchro is a WPF shell around Microsoft Edge WebView2. WebView2 provides the Chromium engine (rendering,
JavaScript, networking, sandboxing, site isolation, SmartScreen); Armchro provides the browser around it:
tabs, profiles, storage, blocking, security UI and customization.

```
┌──────────────────────────── Armchro.App (WPF) ────────────────────────────┐
│ App / AppServices ── single instance, startup, window registry, timers    │
│ ProfileContext ───── one per open profile: settings, DB, engine, stats    │
│ MainWindow ───────── tab strip, toolbar, address bar, panels              │
│   ├ Tabs (BrowserTab + WebView2)      ContentBlocker (request filter)     │
│   ├ DownloadService                    PermissionPrompt                    │
│   └ NetworkMonitor (DevTools, on demand)                                  │
│ Secondary windows: Settings, Library, Privacy dashboard, Security center, │
│   Performance manager, Network monitor, Profiles, theme editor, dialogs   │
│ ThemeManager ─────── Theme → DynamicResource dictionary (live restyling)  │
│ Internal pages ───── newtab / warning (embedded HTML, private host)       │
└──────────────────────────────────┬────────────────────────────────────────┘
                                   │ uses
┌──────────────────────── Armchro.Core (no UI) ─────────────────────────────┐
│ Settings: BrowserSettings, AppSettings, JsonStore, SearchEngines, Backup  │
│ Profiles: ProfileManager                Sessions: SessionStore            │
│ Data: ProfileDatabase (SQLite) + History, Bookmarks, Downloads,           │
│       Permissions, SecurityEvents, BlockStats repositories, BookmarkHtml  │
│ Privacy: FilterParser, FilterEngine(+Builder), FilterListManager,         │
│          BuiltInFilters, PrivacyStats                                      │
│ Security: DefenderScanner, DownloadRiskAnalyzer, MarkOfTheWeb             │
│ Navigation: Omnibox, DomainUtils        Themes: Theme, ThemePresets       │
│ Platform: CpuSampler, StartupRegistration   Logging: Log                  │
└────────────────────────────────────────────────────────────────────────────┘
```

### Android app (0.4.0)

`src/Armchro.Android` is a second shell around the same `Armchro.Core` (which targets both `net10.0-windows`
and `net10.0`). It is a single Android activity built from code, without XML layouts or AndroidX libraries:

| File | Role |
|---|---|
| `MainActivity.cs` | Layout (tab strip, toolbar, find bar, progress, web view area), theme, system bars and keyboard insets, Back handling, full-screen video, session save and restore |
| `MainActivity.Tabs.cs` | Tabs and their `WebView` settings, navigation, start page, address bar suggestions, events from the web views |
| `MainActivity.Menus.cs` | Menu, settings, theme and search engine pickers, bookmarks, history, clear data, downloads, file uploads, links to other apps |
| `TabClients.cs` | `WebViewClient` (request blocking in `ShouldInterceptRequest`, dangerous-site page, certificate errors, renderer crashes) and `WebChromeClient` (progress, pop-ups, uploads, full screen, permissions) |
| `MobileServices.cs` | The profile: settings, database, filter lists, blocking decisions (same rules as `ContentBlocker` on Windows) |
| `ThemeStyle.cs`, `Pages.cs`, `SettingsPage.cs`, `Widgets.cs` | Theme colours and drawables (tab look, glow, gradient), start and warning pages, settings rows, list rows |

`ShouldInterceptRequest` runs on WebView's network threads, in parallel. A built `FilterEngine` is never
changed afterwards, and each check keeps its state in a per-call `MatchContext`, so parallel checks are safe.

The modules named in the original specification map to code as follows:

| Specification module | Implementation |
|---|---|
| BrowserCore | `MainWindow.Tabs.cs` (engine creation and events), `WebAssets`, `Omnibox` |
| ProfileManager | `Core/Profiles/ProfileManager.cs`, `App/Services/ProfileContext.cs` |
| TabManager | `MainWindow.Tabs.cs`, `MainWindow.Groups.cs` (tab groups, vertical list), `Browser/BrowserTab.cs`, `Core/Sessions` |
| ThemeManager | `App/Theming/ThemeManager.cs`, `Controls.xaml`, `Core/Themes` |
| PrivacyManager | `Core/Privacy/*`, `App/Services/ContentBlocker.cs` |
| SecurityManager | `Core/Security/*`, `Browser/SiteSecurity.cs`, permission handling in `MainWindow.Tabs.cs` |
| PerformanceManager | `ManageBackgroundTabsAsync` in `MainWindow.Tabs.cs`, `PerformanceWindow`, `CpuSampler` |
| NetworkMonitor | `App/Services/NetworkMonitor.cs`, `NetworkMonitorWindow` |
| DownloadManager | `App/Services/DownloadService.cs`, `Core/Data/DownloadRepository.cs` |
| SettingsManager | `Core/Settings/*`, `SettingsWindow` |
| DatabaseManager | `Core/Data/ProfileDatabase.cs` and repositories |
| UpdateManager | `Core/Updates/*` (signed manifest, staging, installer), `Services/UpdateService.cs`; filter lists have their own updater |

## Profiles and isolation

All profiles share one WebView2 environment (one Chromium browser process tree) whose user data folder is
`Engine/`. Each Armchro profile gets its own **engine profile** in it: every web view of a profile is
created with `CoreWebView2ControllerOptions.ProfileName = <profile id>`, which Chromium stores in
`Engine/EBWebView/WV2Profile_<id>/`. Cookies, local storage, IndexedDB, cache, service workers, permissions
and saved passwords are kept per engine profile, so they are never shared between Armchro profiles.
`AllowSingleSignOnUsingOSPrimaryAccount` is off, so Windows accounts are not signed in automatically.
(0.1.0 used a separate environment per profile; sharing it saves ~170 MB and 5 processes per additional
open profile, see [PERFORMANCE.md](PERFORMANCE.md).)

Each profile also has its own folder `Profiles/<id>/` with:

- `profile.db` - SQLite database (history, bookmarks, downloads, permissions, security events, statistics).
- `settings.json` - per-profile settings, `session.json` - open windows and tabs, `Backups/`, `Web/`.

Deleting a profile calls `CoreWebView2Profile.Delete()` for its engine profile (through a temporary hidden
web view if none is open), closes its windows and removes its folder.

Private windows use the profile's engine profile with `IsInPrivateModeEnabled`, so their data is in memory
only and discarded when the last private web view closes. Private windows never write history, sessions,
statistics or permissions.

## Tabs and engine lifecycle

- A `BrowserTab` holds the state; its `WebView2` control is created lazily (restored tabs load only when
  shown), so startup cost does not grow with the number of restored tabs.
- Only the active tab's web view is visible; hidden web views are throttled by Chromium. When a window is
  minimized its active web view is hidden too (WebView2 does not notice a minimized host window and would
  keep rendering at full speed), and gets the Low memory target if that setting is on.
- Background policy (every 30 s): `MemoryUsageTargetLevel = Low` for background tabs, `TrySuspendAsync`
  after the sleep interval, and disposal of the web view after the unload interval. When Windows reports
  ≥85% physical memory in use, the least recently used background tab idle for ≥5 minutes is unloaded
  (one per check). Pinned tabs, tabs playing audio, with an open permission prompt or with running
  downloads are exempt; a closed tab with running downloads keeps its engine alive (hidden, muted) until
  they finish. Sleeping frees CPU but not memory; only unloading frees memory (measured in PERFORMANCE.md).
- Renderer crashes show an in-tab "page crashed" panel; a browser-process exit recreates the environment
  and reloads tabs on demand in every profile.

## Typed text (unsaved work)

Every document (main frame and iframes) gets a small document-start script that counts trusted `input`
events. Before a tab is closed, unloaded by hand, or its window or Armchro is closed, `DetectUnsavedWorkAsync`
asks the page and each tracked frame (`CoreWebView2Frame.ExecuteScriptAsync`) whether a field still differs
from its original value or an editor holds text, after the user typed. If so, Armchro asks before discarding
it. Automatic unloading (timer, memory pressure; rules in `Core/Performance/TabLifecyclePolicy`) skips such
tabs and tabs that cannot be checked. A sleeping tab is judged by the check taken right before it slept.

## Startup sequence

1. `App.OnStartup`: single-instance check, crash marker, settings, interface rendering mode (software by
   default; WPF's Direct3D device costs ~0.8 s and ~55 MB and the interface does not need it).
2. `AppServices.Start`: loads the small built-in filter lists, starts loading the full filter lists on a
   low-priority thread, opens the profile (database integrity scan only after an unclean shutdown), starts
   creating the shared WebView2 environment, and opens the main window. The full lists come from the compiled
   cache (about 0.2 s). Without a usable cache (the first start of a data folder, or after an Armchro update) they
   are parsed instead. That parse allocates about 350 MB of short-lived objects, and its garbage collections
   sometimes stall the window. Parsing only after the window is shown was measured and rejected, because sites
   opened right after the start then loaded later (see docs/PERFORMANCE_0.4.0.md).
3. Restored tabs get a `WebView2` only when shown. The first navigation of a web page waits for the full filter
   lists, so it is never loaded with weaker filtering. If they are still not ready after 60 s (a safety net for a
   build that never finishes), the page loads with the built-in lists and a warning says it is not fully
   protected.
4. When the application is idle: compacting garbage collection after the lists are loaded, daily database
   backup.

Each step logs `Startup: <phase> at +<ms> ms` (time since process start).

## Request filtering

Every web view registers a `WebResourceRequested` filter with `RequestSourceKinds.Document`, which covers
the page, all of its iframes (also cross-site ones in their own process) and its dedicated workers. Service
workers and shared workers belong to no single page: exactly one live web view per engine profile (normal
and private are separate engine profiles) also registers `ServiceWorker | SharedWorker`, and hands that role
to another web view when it closes (`ProfileContext.EnsureWorkerRequestFilter`); their requests are judged
with the worker's site as first party (`ContentBlocker.OnWorkerResourceRequested`). Until the full lists are
active after startup, no web page is navigated (`NavigateWhenFiltersReadyAsync`).

For each request the blocker:

1. classifies the resource type (`ResourceContext` → script, image, frame, XHR…),
2. checks the shared `FilterEngine` and the profile's custom-rules engine,
3. answers blocked requests with a local 403 response and records statistics.

`FilterEngine` is immutable and built off the UI thread. At startup the small built-in lists are loaded
instantly, and the full engine (≈300,000 rules with the default lists) is loaded at once on a
below-normal-priority thread and then swapped in. No web page loads before it is active (a 60 s safety net then
loads the page with the built-in lists and says so).

**Where the rules are kept** (0.4.0; `CompactRuleSets.cs`):

- Plain `||host^` rules and hosts-file entries (≈108,000) go into `HostRuleSet`: all host names in one ASCII byte
  array with an open-addressing hash table. It is probed once per host label and stores only the category, list
  and document flag; the rule text is rebuilt when a request is blocked.
- Plain `||host/path` rules (≈160,000, the bulk of the URLhaus malware list) go into `PathRuleSet`: their paths
  are in one ASCII byte array, sorted per host.
  - The rules whose path is a prefix of the request are found by binary search. The largest such path at or before
    the request is checked first, then only shorter prefixes of what both have in common.
  - Among the matching rules, the one added first wins, as before.
  - 0.3.0 compared every rule of the host instead: up to 68,000 for raw.githubusercontent.com.
- All other rules (options, wildcards) are indexed by one distinctive token of their pattern, so each request is
  compared with a handful of rules.

Measured with the default lists (299,848 network rules): the engine keeps 28.9 MB (0.3.0: 53 MB), and one request
check takes 2.7 µs on average (0.3.0: 23.1 µs). Unit tests compare both stores with a straightforward reference
implementation on randomized rules and requests.

**Compiled cache** (`EngineCache.cs`): after a build from the lists, the two compact stores and the original lines
of all other rules are written to `FilterLists\engine.cache`. The next start loads that instead of parsing 20 MB of
text: 183 ms instead of 720 ms, and 62 MB allocated instead of 362 MB.

- The file is written on a low-priority thread after the new engine is already in use (`FilterListManager`), so
  pages waiting for the full lists on a first start are not delayed by it. Writes are serialized, and a write is
  skipped if a newer engine has been built meanwhile.
- The cache is used only when its SHA-256 key matches: the exact `Armchro.Core` build (module version id), the
  format, and for every enabled list, in order, its name, category and the SHA-256 of its text.
- The file ends with a SHA-256 of its contents. A damaged, truncated or foreign file is ignored, and the engine is
  built from the lists again.
- 0.4.1: the file is read as a stream and hashed while it is read, instead of being loaded whole (19 MB in one
  large-object array at every start). Nothing read is used unless the hash over everything matches at the end; a
  header with another format or key is rejected at once (after an update, without reading the rest); every length
  read from the file is checked against the bytes that remain, so a damaged file cannot cause a large allocation.
  The list files are hashed for the key as streams too.
- The other rules are parsed again in their original order under their original list, so the loaded engine equals a
  freshly built one. This is checked by unit tests and by the 72,000-request benchmark corpus.
- Afterwards one aggressive, compacting garbage collection returns the temporary memory to Windows.

The parser recognizes `||host^` rules, plain domains and hosts-file lines without regular expressions.

**Parsing without a compiled cache** (0.4.1; `FilterEngineBuilder.AddFile`, `FilterParser.TryParseHostRule` and
`TryParsePathRule`, `HostRuleSet.Builder`, `PathRuleSet.Builder`): list files are read in blocks into one reused
buffer and split into lines exactly like `File.ReadLines`. The two shapes that make up most of the default lists,
plain host rules and plain `||host/path[^][|][$all]` rules, are recognized on the line as it sits in the buffer and
written straight into the compact stores: no string for the line, no rule object, one string per host name. Only a
strict subset is accepted (no other options, wildcards, exceptions, characters outside printable ASCII, `|` or `^`
inside the path, scheme-only patterns); every other line becomes a string and takes the general parser as before.
Measured with the four default lists: 382 → 98 MB allocated, 53/15/1 → 4/1/0 garbage collections, 254 → 62 ms of
GC pauses. The resulting engine is byte for byte the same as 0.4.0's (every stored rule, index and counter, fresh and
from the cache), checked on the real lists and by unit tests that compare the fast paths with the general parser.

**Stored files** (settings, profiles, sessions, themes, backups; `JsonStore`): 0.4.1 reads and writes them with
JSON metadata generated at build time (`StoredJsonContext`) instead of System.Text.Json's reflection, which compiled
864 methods (about 120 ms) on the interface thread before the window appeared. The options are unchanged, so the
files are read and written exactly as before (unit tests compare both).
Top-level navigations are only checked against the malicious-site lists (ad rules never block a page you
open), in `NavigationStarting`, which redirects to the internal warning page.

Element hiding: site-specific (and optionally generic) selectors are injected as a style sheet on
`DOMContentLoaded`. Pages never receive a messaging channel to the browser (`IsWebMessageEnabled = false`,
no host objects); internal pages receive data through `ExecuteScriptAsync` and request actions by
navigating to `https://app.armchro.internal/action?...`, which the browser intercepts and only honours when
the requesting page is itself an internal page.

## Storage and reliability

- SQLite with WAL journaling, foreign keys and a schema version (`PRAGMA user_version`) for migrations.
- On every open the schema version is read, which detects files SQLite cannot open; a full `PRAGMA quick_check`
  runs after an unclean shutdown, before each daily backup, and on the next start after a failed check.
  A damaged database is moved aside and the newest backup restored.
- Daily online backups via the SQLite backup API (5 kept), never from a database that failed its check.
- JSON settings are written atomically (temp file + move). Damaged JSON is kept as `.corrupt-<time>` and
  defaults are used.
- A `running.lock` marker detects unclean shutdowns; the session (saved every few seconds) is then restored.
- No passwords are stored by Armchro. If password saving is enabled, the Chromium engine stores them
  encrypted with Windows DPAPI.

## Theming

`ThemeManager.Apply` builds one resource dictionary with ~45 brushes, fonts, corner radii and density
sizes and swaps it into a window's merged dictionaries in a single step (nothing happens if the theme is
unchanged). All controls use `DynamicResource`, so switching themes, fonts or density restyles every open
window instantly. Context menus read application-level resources, which follow the active window.

## Security-relevant engine settings

| Setting | Value |
|---|---|
| `IsReputationCheckingRequired` (SmartScreen) | always on |
| `AreBrowserAcceleratorKeysEnabled` | off (Armchro implements the shortcuts) |
| `IsWebMessageEnabled`, `AreHostObjectsAllowed` | off |
| Virtual host for internal pages | `HostResourceAccessKind.Deny` (other origins cannot load them) |
| Certificate errors | engine default (blocking error page), logged as security events |
| Extra command-line switches | only `--disable-gpu` when hardware acceleration is turned off |
