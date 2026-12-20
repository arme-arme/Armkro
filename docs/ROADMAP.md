# Roadmap and known limitations

Everything listed in the README works in 0.3.0. The items below are **not** implemented yet; the UI does
not offer controls for them.

## Not yet implemented

| Item | Notes |
|---|---|
| DNS-over-HTTPS setting inside Armchro | WebView2 offers no supported API for it. Armchro uses the system resolver; encrypted DNS can be turned on in Windows 11 network settings (shown in the Network monitor). |
| Separate "block third-party cookies" switch | WebView2 has no direct API. Use Tracking prevention = Strict, which blocks most third-party tracking cookies. |
| Updates for people without access to the repository | Windows updates itself from this repository's private releases (0.5.0), which needs a GitHub sign-in (`gh`) on the PC. Other people would need a release feed they can reach. |
| Browser extensions | WebView2 extension support is limited and disabled. |
| Code-signed installer (MSIX/MSI) | The release is an unsigned exe plus a per-user PowerShell installer; Windows SmartScreen may warn. |
| Sync between PCs | Use Settings → Backup and restore to move settings and bookmarks. |
| Dragging tabs between windows | Tabs can be reordered within a window. |
| Regex filter rules, scriptlets, redirect rules | Skipped by the filter engine (see PRIVACY_AND_SECURITY.md). YouTube video ads are handled by a built-in script instead (Windows and Android). |
| Public Suffix List | Third-party detection uses a built-in list of common multi-label suffixes. |

## Android (0.4.0 test release)

Not yet in the Android app; see [ANDROID.md](ANDROID.md#not-in-the-android-version-yet) for details:
profiles and private tabs, camera, microphone and location for sites, bookmark folders and editing, theme
editor, custom filter rules editor, privacy dashboard, `blob:` / `data:` downloads, Global Privacy Control
header, publishing on Google Play and automatic updates. The Android app has only been checked on an Android 15
emulator, not on a real phone, and has no automated UI tests yet.

## Known limitations

- Accessibility: controls are named and reachable by keyboard (checked through UI Automation and by pressing
  Tab in the real window), but it was **not** tested with an actual screen reader (Narrator, NVDA, JAWS). The
  tab strip is announced as a list of items, not as tabs, and tabs themselves are not Tab stops (switch with
  Ctrl+Tab, Ctrl+PageUp/PageDown or Ctrl+1..8). Secondary windows (Settings, Library, Security center) were not
  audited.
- Typed-text protection covers form fields and editors; other unsaved page state (for example a drawing on a
  canvas) is not detected. Typed text is lost when a page's process crashes, and in every page when the engine's
  browser process fails (WebView2 cannot restore form contents; Armchro keeps the tabs and says so).
- A page that does not answer the typed-text check within two seconds (frozen, very busy, or showing a script
  dialog) is treated as possibly holding typed text: closing it asks first.
- When the WebView2 Runtime updates while Armchro runs, the old engine version keeps running until Armchro is
  restarted (Armchro shows a note). The note could not be tested with a real runtime update.
- A profile that is being deleted is ignored by Armchro 0.2.0 after a rollback (0.2.0 does not know the
  "deletion pending" mark and shows the profile as normal; 0.3.0 finishes the deletion when it runs again).
- If `profiles.json` is damaged, Armchro starts with a new default profile; the other profiles' data stays on
  disk (with the damaged file kept as `profiles.json.corrupt-*`) but is not listed until the file is repaired.
- The release is not code signed; verify the zip's SHA-256 (see INSTALL.md).
- Unloaded tabs (Performance manager or automatic unloading) reload their page when opened and lose their
  back/forward history. Sleeping tabs keep everything.
- The memory shown for a tab is its renderer process; tabs from the same site may share one process (shown
  as "shared by N tabs").
- `data:` URLs typed in the address bar are shown percent-encoded after navigation.
- Some services restrict sign-in from embedded Chromium. Signing in to a real Google account was **not**
  tested for this release (no test account was used); Google Search and other Google pages load normally.
  If Google refuses a sign-in, please report it.

## Next steps (proposed)

1. Code-signed package (a certificate), so that Windows also knows who made Armchro.exe.
2. Tab groups and tab search.
3. Per-site zoom memory and site-specific settings page.
4. Reading list and a reader view.
5. Larger automated UI test suite (WinAppDriver / FlaUI) and scheduled benchmark runs.
6. Startup: load rarely used main-window panels on demand (main window XAML is now the largest startup
   phase, ~550 ms on the test PC; see PERFORMANCE.md).
