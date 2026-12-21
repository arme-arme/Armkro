# Code signing policy

> **Status (2026-12-21): being applied for, not in place.** Armkro is applying for free code signing from the SignPath
> Foundation. Until the application is approved and the first signed release is out, Armkro.exe and the installer
> are **not signed**: Windows SmartScreen warns before the first start. Compare the SHA-256 published with each
> release before running a download. This page will say so here, in the README and in the release notes once a
> release is signed.

Once approved: free code signing provided by [SignPath.io](https://about.signpath.io), certificate by
[SignPath Foundation](https://signpath.org).

The same policy is on the website: https://armkro.pages.dev/code-signing

## What is signed

- `Armkro.exe`, the Windows program, and `Armkro-Setup-<version>.exe`, its installer.
- Only files built by the [Release build](../.github/workflows/release.yml) workflow on GitHub-hosted runners, from
  the `main` branch of https://github.com/arme-arme/Armkro, are submitted for signing. SignPath checks that each
  file came out of that workflow run (origin verification) before signing it.
- Every signing request is approved by hand by an approver (below) after checking which commit and workflow run it
  comes from. Nothing built on a personal computer is ever signed with this certificate.
- Every signed file carries the product name `Armkro` and the same product version (for example
  `0.6.2+git.0123456789ab`, the version plus the commit it was built from).

Not signed with this certificate:

- The Android APK: it is signed with the project's own Android key, as Android requires.
- The automatic-update description (`armkro-win-x64.update.json`): it is signed with the project's update key, which
  Armkro checks before installing an update. That key is not a code-signing certificate.
- Third-party files: the Inno Setup uninstaller inside the installer, and the Microsoft Edge WebView2 Runtime, which
  Armkro uses but does not ship.

## Team and roles

Armkro is a one-person project. The same person holds every role:

| Role | Who |
|---|---|
| Author (may change the source without further review) | [arme-arme](https://github.com/arme-arme) |
| Reviewer (reviews every change from anyone else, such as pull requests, before it is merged) | [arme-arme](https://github.com/arme-arme) |
| Approver (approves each signing request) | [arme-arme](https://github.com/arme-arme) |

The GitHub account and the SignPath account of every team member use multi-factor authentication. Changes from
other people only reach `main` through a reviewed pull request. If the team grows, this list is updated before the
new person gets any role.

## Privacy

This program will not transfer any information to other networked systems unless specifically requested by the
user or the person installing or operating it.

In practice: no telemetry, usage statistics or crash reports. Armkro downloads its blocking lists from their
publishers and, on Windows, checks GitHub for new versions (can be turned off in Settings, About); neither request
carries anything about you or your browsing. Pages you visit and the search engine you pick receive what any browser
sends them, and the browser engine's own Microsoft or Google safety checks work under their privacy policies. The
details: [Privacy and security](PRIVACY_AND_SECURITY.md) and the website's [privacy policy](https://armkro.pages.dev/privacy), which also covers the website.

## Installing and uninstalling

The installer is per-user: no administrator rights, and it changes nothing outside the current Windows user's
account. It installs into `%LOCALAPPDATA%\Programs\Armkro`, adds a Start menu entry and offers a desktop shortcut.
Armkro can be removed in Windows Settings, Apps (or with `uninstall.ps1` from the zip). Browsing data in
`%LOCALAPPDATA%\Armkro` is kept unless you delete it.

## Reporting misuse

If you find a file signed with Armkro's certificate that you think was not built from this repository, or that
behaves in a way this policy does not describe, report it privately (see [SECURITY.md](../SECURITY.md)) and to
SignPath at support@signpath.io.

---

## For the maintainer: setting it up after approval

SignPath sets up the organization and the project after approving the application. Then:

1. **GitHub:** install the [SignPath GitHub App](https://github.com/apps/signpath) for `arme-arme/Armkro` only.
2. **SignPath project:** repository URL `https://github.com/arme-arme/Armkro`; link the trusted build system
   **GitHub.com**.
3. **Artifact configurations:** create two, with the slugs `program` and `installer`, and paste
   [.signpath/artifact-configurations/program.xml](../.signpath/artifact-configurations/program.xml) and
   [installer.xml](../.signpath/artifact-configurations/installer.xml). Both take the parameter `version`, which the
   workflow fills in with the product version it read from Armkro.exe.
4. **Signing policy** with the slug `release-signing` (the release certificate): approval process on, approver
   arme-arme, 1 approval required; trusted build system verification on; **Verify origin** on; allowed branch names
   `main`. Submitter: a CI user (not an interactive account).
5. **Secrets:** create an API token for the CI user. In the repository settings (Secrets and variables, Actions) add
   the secret `SIGNPATH_API_TOKEN` and the variables `SIGNPATH_ORGANIZATION_ID` and `SIGNPATH_PROJECT_SLUG`. Never put
   the token anywhere else.
6. **First signed build:** run **Release build** on `main`. It stops twice, at "Sign the program" and "Sign the
   installer", until the request is approved on signpath.io. Check that the request shows the expected commit and
   workflow run before approving. The workflow fails if a signature is not valid.

Open point to check on the first signing request: Inno Setup pads the installer's version strings with spaces
(`Armkro` followed by blanks). If SignPath compares product name and version exactly and refuses the installer, ask
SignPath how they want Inno Setup installers configured.

### Releasing a signed build

1. Download the `armkro-windows-release` artifact of the approved run and unzip it into a new empty folder.
2. Check `program\Armkro.exe` and `installer\Armkro-Setup-<version>.exe`: Properties, Digital Signatures, signer
   SignPath Foundation; the SHA-256 files match.
3. On the PC with the update key: `powershell -ExecutionPolicy Bypass -File tools\build-release.ps1 -ProgramDir
   <folder>\program`. This packages the signed program as it is (no rebuild) into the zip and writes and signs the
   automatic-update description with the build number the workflow stamped into the program.
4. Publish the GitHub release with the zip, the signed installer, the APK, `armkro-win-x64.update.json` and its
   `.sig`, plus the stable-name copies (`Armkro-Setup.exe`, `Armkro-win-x64.zip`, `Armkro-android.apk`) the website
   links to. Release notes: link this code signing policy.
5. Only then change the status at the top of this page, the README, SECURITY.md and the website's code signing
   page to say which release is the first signed one.
