# Armkro user guide

## The window

- **Tab strip**: click to switch, middle-click or × to close, drag to reorder, right-click for more
  (pin, mute, duplicate, put to sleep, unload, close others). Faded tab titles are sleeping or unloaded tabs.
- **Toolbar**: back / forward (right-click for history), reload (Shift or Ctrl for a hard reload), home.
- **Address bar**: type an address or a search. Suggestions come from your bookmarks and history; the
  first suggestion is chosen with Enter. Alt+Enter opens in a new tab, Ctrl+Enter adds `www.` and `.com`.
  Start with `?` to force a search. Shift+Delete removes a highlighted history suggestion.
- **Site information** (icon left of the address): connection security, certificate details, permissions
  for the site, delete the site's cookies and data.
- **Blocking button** (power symbol in the address bar, left of the shield): one click turns ad and tracker blocking
  off for the current site and reloads the page; it then shows "Off" in the warning colour. Click again to turn it back on.
- **Shield** (right side of the address bar): number of blocked requests on the page, by type.
- **Star**: bookmark the page (Ctrl+D) and choose its name and folder.
- **Right side**: downloads, bookmarks, history, performance manager (optional), sidebar, profile, menu (⋯).

## Keyboard shortcuts

| Action | Shortcut |
|---|---|
| New tab / new window / new private window | Ctrl+T / Ctrl+N / Ctrl+Shift+N |
| Close tab / close window | Ctrl+W or Ctrl+F4 / Ctrl+Shift+W |
| Reopen closed tab | Ctrl+Shift+T |
| Next / previous tab | Ctrl+Tab or Ctrl+PgDn / Ctrl+Shift+Tab or Ctrl+PgUp |
| Go to tab 1-8 / last tab | Ctrl+1 … Ctrl+8 / Ctrl+9 |
| Move tab left / right | Ctrl+Shift+PgUp / Ctrl+Shift+PgDn |
| Address bar | Ctrl+L, Alt+D, F6 |
| Back / forward / home | Alt+Left / Alt+Right / Alt+Home (mouse side buttons work too) |
| Reload / hard reload / stop | F5 or Ctrl+R / Ctrl+F5, Shift+F5 or Ctrl+Shift+R / Esc |
| Find on page / next / previous | Ctrl+F / F3 or Enter / Shift+F3 or Shift+Enter |
| Zoom in / out / reset | Ctrl+Plus / Ctrl+Minus / Ctrl+0 (Ctrl+mouse wheel too) |
| Bookmark page / bookmarks bar / bookmark manager | Ctrl+D / Ctrl+Shift+B / Ctrl+Shift+O |
| History / downloads / clear browsing data | Ctrl+H / Ctrl+J / Ctrl+Shift+Delete |
| Sidebar | Ctrl+Shift+S |
| Print | Ctrl+P |
| Full screen | F11 (Esc leaves full screen) |
| Developer tools | F12 or Ctrl+Shift+I |
| Menu | Alt+F or Alt+E |

## Profiles and Google accounts

Each profile is a completely separate browser: its own cookies, sign-ins, history, bookmarks, settings and
site data. To use several Google accounts without them mixing, create one profile per account:

1. Click the round profile button (top right) → **Add profile**, give it a name (for example *School*),
   a colour and optionally an emoji.
2. A window for the new profile opens. Sign in to Google there.
3. Switch with the profile button; each profile keeps its own windows and stays signed in.

Manage, rename or delete profiles in **Settings → Profiles** or the profile button → **Manage profiles**.
Deleting a profile permanently removes all of its data from the PC.

**Who's using Armkro?** shows every profile as a card: click one to open it, **Add** to create one, and **⋯** on a
card to change its name, picture or colour, or to delete it. It appears when Armkro starts as soon as you have a second
profile; the **Show on startup** switch in that window (or **Settings → Profiles**) turns that off. You can also open it
from the profile button. A link opened from another program skips it and opens in the profile you used last.

Profiles exist only on this PC and have no password, so you cannot be locked out of one, but anyone who uses your
Windows account can open them. A site you sign in to stays signed in until you sign out, its cookies are deleted, or the
site ends the sign-in itself (for example after a password change).

**Private windows** (Ctrl+Shift+N) use the current profile's settings but keep no history, and their
cookies and site data are deleted when the last private window of that profile closes.

## Customization (Settings → Appearance and New tab page)

- Pick one of the 12 themes (including the neon themes Neon Night, Synthwave, Toxic Lime and Neon Sunset), or
  **Create custom theme…**: start from a background and accent colour (or one of the eight neon accents) and
  adjust every colour with a live preview. Themes can be exported and imported as `.json` files.
- **Tab look**: make the tab backgrounds solid, see-through or invisible, and optionally let the active tab
  glow in the accent colour. Below solid, the active tab is underlined in the accent colour. In the theme
  editor you can also give the window frame a gradient (a second frame colour).
- Font, font size, square or rounded corners and compact / normal / comfortable density. Changing these or
  the tab look on a built-in theme creates your own copy of it.
- Tabs on top or vertical tabs on the left or right; sidebar on the left or right. Ctrl+Shift+comma switches between tabs on
  top and the vertical list. The button at the top of the list shrinks it to icons; drag its edge to change the width.
- Choose which toolbar buttons are shown; show or hide the bookmarks bar.
- New tab page: search box, clock and greeting, shortcuts (add and remove them on the page itself),
  most-visited sites, tiles per row, background image and darkening.
- Everything applies instantly, without restarting.

## Privacy

- Ads and trackers are blocked by default with EasyList, EasyPrivacy and Armkro's built-in lists.
  Lists update automatically every 4 days (Settings → Privacy → Update lists now to force it).
- If a site misbehaves, click the power symbol in the address bar to turn blocking off for that site. Armkro remembers it
  for the site (with its subdomains) in this profile; the list is in **Settings → Privacy**. In a private window the
  change is only kept until the last private window closes. If you typed something on the page, Armkro asks before
  reloading it. Protection against dangerous (malware / phishing) sites stays on even then, and so does the browser
  engine's own tracking prevention (below), which can only be set for all sites.
- Add your own rules in **Settings → Privacy → Custom rules** (Adblock Plus syntax), or add more lists by URL.
- **Tracking prevention** (Off / Basic / Balanced / Strict) is the browser engine's own protection; Strict
  also blocks most third-party tracking cookies.
- The **Privacy dashboard** shows what was blocked, by category, per day and per domain.
- **Manage cookies** lists cookies per site and deletes them; **Clear browsing data** removes history,
  cookies, cache, autofill and more for a chosen time range.

## Security

- Microsoft Defender SmartScreen checks pages and downloads (always on).
- Finished downloads are scanned with Microsoft Defender when it is available; files that can run programs
  or disguise their type are flagged and need confirmation to open.
- Sites on malware and phishing lists show a red warning page. You can go back, or continue after reading
  the details; that choice is recorded in the **Security center**.
- Sites ask before using the camera, microphone, location, notifications, clipboard and similar features.
  Choose Allow or Block (optionally remembered). Review and change decisions in the site information panel
  or **Security center → Site permissions**.

## Performance

- Inactive tabs go to sleep after 15 minutes (configurable) and are fully unloaded after 2 hours
  (configurable or off). Tabs playing audio, downloading or waiting for a permission answer never sleep.
  Add sites that must never sleep in **Settings → Performance**.
- Sleeping stops a tab's scripts and timers (less CPU and battery) but keeps its memory. Unloading frees
  the memory; the page reloads when you open the tab again.
- When Windows is running out of memory (85% or more in use), Armkro unloads the background tab you have
  not used for the longest time (at least 5 minutes idle), one tab every 30 seconds. Pinned tabs and tabs
  playing audio or downloading are never unloaded.
- A minimized window stops drawing its page, so animations and videos no longer use CPU in the
  background. Sound keeps playing.
- The Armkro interface (tabs, toolbar, panels) is drawn without the GPU by default because that starts
  faster and uses less memory; web pages always use the GPU when **Hardware acceleration** is on. To draw
  the interface with the GPU as well, tick **Settings → Performance → Also draw the Armkro interface with
  the GPU** and restart.
- The **Performance manager** shows measured memory and CPU of the engine's processes, of Armkro's own
  process and of each tab, with Sleep / Unload / Show buttons.
- **Network monitor** (menu) lists every request of the window's tabs while it is open.

## Downloads

The downloads button shows progress, speed and scan result. Pause, resume, cancel, open or show in folder.
Choose the download folder, or ask every time, in **Settings → Downloads**.

## Backup

**Settings → Backup and restore**: export settings (including custom themes) and bookmarks to a `.zip` and
restore them later or on another PC. The profile database is also backed up automatically every day.

## Data locations

| What | Where |
|---|---|
| Profiles (database, settings, session) | `%LOCALAPPDATA%\Armkro\Profiles\<profile id>` |
| Web data of all profiles (cookies, storage, cache; kept separately per profile) | `%LOCALAPPDATA%\Armkro\Engine` |
| App settings and filter lists | `%LOCALAPPDATA%\Armkro\app.json`, `FilterLists\` |
| Logs | `%LOCALAPPDATA%\Armkro\Logs` |

## Tab groups

- Right-click a tab → **Add to group** → **New group…**, or pick a group that exists. Tabs of a group stand together and
  carry its colour. Dragging a tab onto a tab of a group (or onto the group's label) puts it in; dragging it out, or
  **Remove from group**, takes it out. Links opened in a new tab stay in the group.
- Click the label to fold the group (its tabs are hidden, not closed) and again to unfold it. Ctrl+Tab skips folded tabs.
- Right-click the label to rename it, change the colour, open a new tab in it, ungroup or close it. Drag the label to move
  the whole group. Groups come back after a restart. Pinned tabs are never in a group.

## Updates

Armkro looks for a new version on GitHub every six hours, downloads it in the background and installs it when you close
Armkro (**Restart now** does it at once and opens your tabs again). Settings → About shows what it is doing, has
**Check for updates**, and the switch that turns automatic updates off.

- It reads the releases of github.com/arme-arme/Armkro over HTTPS. While that repository is private, it needs the GitHub
  command-line program (`gh`) signed in on this PC instead. Either way only a build signed with Armkro's update key is
  installed.
- Before every update Armkro keeps the version you have and a copy of your browsing data (without caches) in the
  `Updates` folder of its data folder. The two newest programs and one data copy are kept, the data for at most two weeks.
  Clearing browsing data or deleting a profile deletes the data copy too.
- **Go back to the previous version** (Settings → About) puts the old program back. Your data stays as it is, unless you
  tick the box that also puts back the data from before the update. A version you left is not installed again.
- An update that fails to start twice is undone automatically at the next start.
