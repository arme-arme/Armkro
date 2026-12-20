# Installing Armkro

## Requirements

- Windows 10 version 1809 or later, or Windows 11, 64-bit (x64).
- Microsoft Edge WebView2 Runtime (the browser engine). It is built into Windows 11 and installed together
  with Microsoft Edge on Windows 10. If it is missing, Armkro tells you and offers to open Microsoft's
  download page: <https://developer.microsoft.com/microsoft-edge/webview2/>.
- No .NET installation is needed: the release `Armkro.exe` is self-contained.

## Install (recommended)

1. Unzip `Armkro-<version>-win-x64.zip`.
2. Right-click `install.ps1` → **Run with PowerShell**, or from a terminal in that folder:

   ```powershell
   powershell -ExecutionPolicy Bypass -File install.ps1
   ```

   Add `-DesktopShortcut` for a desktop shortcut.

The installer works per user and needs no administrator rights. Before it changes anything it checks:

- **Integrity**: the files it installs (`Armkro.exe`, `install.ps1`, `uninstall.ps1`) against `SHA256SUMS.txt`.
  A damaged or modified package is refused. `SHA256SUMS.txt` lists the documents too, for checking by hand.
- **Signature**: a broken digital signature is refused; an unsigned build is reported (see below); an
  installation that is signed is never replaced by an unsigned or differently signed build without
  `-AllowSignerChange`.
- **Version**: an older package does not silently replace a newer installation (`-AllowDowngrade` to force).
- **Running copy**: Armkro must not be running from the installation folder.

Then it copies `Armkro.exe` to `%LOCALAPPDATA%\Programs\Armkro` through a verified temporary copy, keeps
the previous version as `Armkro.previous.exe`, creates Start menu shortcuts and registers Armkro in
**Settings → Apps**. If anything fails, it puts the previous version back and says so.

Last, it checks the browser engine: its program files, not only its registry entry (Windows Sandbox and a
damaged installation list a version whose files are missing). It ends with either
`Browser engine: Microsoft Edge WebView2 Runtime <version>.` or a warning that begins
`Armkro cannot start yet`, which says what to install. The installation itself has succeeded in both cases
(exit code 0); install the runtime, then start Armkro.

**The release is not code signed** (that needs a paid certificate); `RELEASE-MANIFEST.json` in the package
records this (`"signed": false`) together with the build identifier, the exact sources (`sourceTreeSha256`) and the
SHA-256 of every file. Verify your download instead: compare
the SHA-256 of the zip with the one published with the release:

```powershell
Get-FileHash Armchro-0.3.0-win-x64.zip -Algorithm SHA256
```

Windows SmartScreen may warn that the file is from an unknown publisher. Choose **More info → Run anyway**
only if the hash matches.

## Portable use

`Armkro.exe` can be started from any folder without installing. Data is stored in `%LOCALAPPDATA%\Armkro`
unless the environment variable `ARMKRO_DATA_DIR` points to another folder (for example a USB drive). Each
data folder has its own running Armkro: a portable copy never hands its addresses to an installed Armkro.

## Updating and rolling back

From 0.5.0 Armkro updates itself (see "Updates" in USER_GUIDE.md). It replaces `Armkro.exe` wherever it is running
from, and Windows' list of installed apps may keep showing the version the installer put there. By hand:

Close Armkro and run the new version's `install.ps1`. Profiles, bookmarks, history, settings and cookies
are kept, because they live in `%LOCALAPPDATA%\Armkro`, separately from the program.

To return to the version you had before the last update:

```powershell
powershell -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\Programs\Armkro\install.ps1" -Rollback
```

## Uninstalling

Use **Settings → Apps → Armkro Browser → Uninstall**, or run:

```powershell
powershell -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\Programs\Armkro\uninstall.ps1"
```

Close Armkro first; the uninstaller waits up to 20 seconds and never closes it for you. It lists what it
removed. Your data stays in `%LOCALAPPDATA%\Armkro`; to remove it too, add `-RemoveUserData` (this
permanently deletes all profiles, including saved sign-ins, bookmarks and history). Files you downloaded are
always kept. If anything could not be removed, the uninstaller names it and ends with exit code 1.

## Command line

```
Armkro.exe [urls...] [--private] [--profile=<id>] [--new-window]
```

- URLs open as tabs in the running window (or a new one).
- `--private` opens a private window.
- `--profile=<id>` opens a specific profile (ids are folder names under `%LOCALAPPDATA%\Armkro\Profiles`).
