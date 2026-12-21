# Privacy and security

## What Armkro sends over the network by itself

Besides the pages you visit, Armkro makes only these requests:

| Request | When | Data sent |
|---|---|---|
| Filter-list downloads (easylist.to, malware-filter.gitlab.io, and any list you add) | ~20 s after start, then when lists are older than 4 days | A plain HTTP GET with the user agent `ArmkroBrowser` (no version), no cookies. Nothing about your browsing. |
| Search suggestions | Only if you turn on **Show search suggestions while typing** (off by default), never in private windows | The text you type in the address bar, to your chosen search engine. No cookies are stored or sent, and each profile uses its own connections, so the search engine cannot link your profiles through these requests. |
| Armkro updates (Windows, from 0.5.0) | On, every six hours; can be turned off | From 0.6.1: an HTTPS request for this repository's releases on GitHub (`api.github.com`, user agent `Armkro-Updater`, no account, no cookies), so GitHub sees the IP address. Only if GitHub answers 404 (as it did while the repository was private) does Armkro ask the GitHub program (`gh`) signed in on the PC instead, and GitHub then sees that account; Armkro never reads or stores its access token. 0.5.x always used `gh`. Nothing about browsing is sent. |
| Microsoft services used by the engine | Managed by WebView2 | SmartScreen reputation checks (Microsoft Defender SmartScreen) and engine component updates, as in Microsoft Edge. |

Armkro has no telemetry, no analytics and no account system. History, bookmarks and settings never
leave your PC unless you export them.

## What is stored on your PC

- Per profile: history, bookmarks, download list, site permissions, security events and daily blocking
  counts (domain and category only, never page addresses) in `profile.db`; settings; open tabs.
- Cookies, site storage and cache: in the profile's Chromium data folder, managed by the engine.
- Passwords: not saved unless you turn on **Offer to save passwords**; then the engine stores them
  encrypted with Windows DPAPI. Armkro itself never stores passwords.
- Filter lists, and since 0.4.0 their compiled form (`FilterLists\engine.cache`, about 19 MB). It contains only the
  lists' rules and nothing about your browsing.
- Logs contain diagnostic messages and never full page addresses.
- A user name or password written into an address (`https://user:password@host/`) is never stored or shown: it is removed before anything is saved (history, open tabs, bookmarks, downloads, security events).

## Ad and tracker blocking

- Engine: Adblock Plus / EasyList syntax - network rules with `||`, `|`, `^`, `*` and the options
  `third-party`, `first-party`, resource types, `domain=`, `important`, `match-case`, `document`,
  `elemhide`, `generichide`; element-hiding rules (`##`, `#@#`); hosts files; plain domain lists.
- Skipped on purpose (they could block more than intended if partially implemented): regular-expression
  rules, `$redirect`, `$csp`, `$removeparam`, `$popup`, scriptlets (`##+js`) and procedural cosmetic
  filters. The number of skipped lines is shown in the log.
- YouTube video ads (Windows and Android): network rules cannot stop them (they come from the same servers as the
  video), so Armkro has one fixed, built-in script instead of list scriptlets. It runs only on YouTube's own hosts
  (youtube.com, m., music., youtube-nocookie.com), removes the `adPlacements`, `adSlots` and `playerAds` fields from
  the player data, and hurries past an ad that still starts (Skip button, muted 16x playback; it never seeks). It is on
  when ad blocking is on. Pausing blocking for a site follows the page in the tab: a YouTube video embedded in a paused
  site is left alone. In a frame the script learns the page from `location.ancestorOrigins`; when the browser hides it
  the script acts (it never turns blocking off on a missing answer). Rule-based whole-page exceptions are honoured for
  YouTube's own pages only. It sends nothing and gives the page no channel to the browser. On Android it is a
  document-start script limited to YouTube's HTTPS origins; very old WebView versions get it slightly later, in the top
  frame only. YouTube changes often, so this may need updates; feed and banner ads on YouTube still rely on the lists'
  element-hiding rules.
- YouTube's answer to removed ads (since 0.5.2, www.youtube.com only): YouTube's streaming server can hold the video
  back for about as long as the ad would have run ("fake buffering"), and the page then shows "Experiencing
  interruptions?". The script hides that message. When it comes while the player has no video data at all, the script
  loads the video again and asks YouTube for a playback without an ad slot (four request variants taken from uBlock
  Origin's current YouTube filters, tried in turn; the next one if YouTube still holds the video back or refuses it).
  Only the player request to YouTube is changed, nothing is changed before such a stall, and after the fourth variant
  the player is left alone. It also disarms the page's "abnormality detected" handler. Pausing blocking for YouTube turns
  all of this off.
- Page navigations you start are never blocked by ad rules; only the malicious-site lists can stop a page,
  and then with a warning you can read and bypass.
- Turning blocking off for a site never disables malicious-site protection: the warning page and the blocking of requests
  to listed malicious hosts do not look at that list (end-to-end tested).
- Sites switched off in a private window are kept in memory only, never in the settings file, and are forgotten when the
  profile's last private window closes.

## Security protections

| Protection | Source |
|---|---|
| Sandboxing, site isolation, certificate validation, mixed-content blocking | Chromium (WebView2), unmodified |
| Malicious page and download reputation | Microsoft Defender SmartScreen (always on; for programs it may hold, its Keep/Delete choice is shown in the engine's download panel; Armkro never decides for you) |
| Malware and phishing site lists | URLhaus and Phishing URL Blocklist (malware-filter project) |
| Download malware scanning | Microsoft Defender (`MpCmdRun.exe`) when available |
| Risky download warnings | Armkro's analysis: file types Windows runs or follows, double extensions, look-alike and invisible characters, the server's MIME type, program content behind a harmless name, programs inside ZIP files |
| Mark of the Web | Added to downloads so Windows and Office treat them as internet files |
| Permission prompts | Camera, microphone, location, notifications, clipboard, sensors, MIDI, file editing, fonts, window management, automatic downloads |

Armkro does **not** include an antivirus engine and does not claim complete protection. When Microsoft
Defender is unavailable (for example because another antivirus product replaced it), downloads are shown
as "not scanned".

## Isolation between profiles

Every profile has its own engine profile (cookies, sign-ins such as different Google accounts, storage,
IndexedDB, Cache Storage, service workers, permissions, HTTP authentication and HTTP cache), its own
database and settings; nothing is shared, which the end-to-end tests verify. Deleting a profile closes its
windows, asks the engine to delete its data and deletes its folder. The engine does not always finish its part when it exits, so Armkro removes whatever is left of the profile's cookies, cache and storage at its next start, before the engine runs; until then that data can still be on disk. If a
file is in use, the profile stays listed as "deletion not finished" and is removed at the next start.

## Android (0.4.0)

The Android app uses the same blocker and lists, and sends the same Armkro traffic (filter-list downloads
only). The differences:

- **Web engine:** Android System WebView (Chromium, updated by Google Play) instead of WebView2. Google Safe
  Browsing in WebView is turned on. Android does not offer SmartScreen, Defender scanning or Mark of the Web.
- **Certificate errors** are never bypassed: the page is not loaded, and there is no "continue anyway".
- **Dangerous-site lists** show a warning page with "Go back" and "Continue anyway". The "continue" link only
  works with a secret that changes at every app start, so a web page cannot fake it.
- **One cookie store:** all tabs share cookies (no profiles, no private tabs yet). Third-party cookies can be
  blocked in Settings.
- **Sites get no camera, microphone or location access** in this version. Requests are refused.
- **Links to other apps** (`tel:`, `mailto:`, `intent:` and others) only open after a tap on the page and a
  confirmation. `intent:` links can only open activities that accept browser links, never a component the
  page chooses.
- **Storage:** app-private storage, excluded from Android cloud backup. Uninstalling removes everything.
- **Resource types:** WebView does not report them, so the blocker guesses them (see [ANDROID.md](ANDROID.md)).
- **Signing:** the APK is signed with Armkro's own key (not Google Play signing). Android shows a warning when
  you install it from a file.

What was and was not tested on Android: see [TESTING.md](TESTING.md#android-040). Android is a new platform for
Armkro and has had much less testing than the Windows app.

## Reporting problems

Use the Security center's event history and the log folder (Settings → About) when investigating an issue.
