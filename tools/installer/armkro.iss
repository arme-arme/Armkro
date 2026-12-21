; Armkro installer (Inno Setup 7). Built by tools\build-installer.ps1 from a published Armkro.exe:
;   iscc /DAppVersion=0.6.0 /DSourceExe=<folder>\Armkro.exe /DOutputDir=<folder> tools\installer\armkro.iss
; Installs for the current Windows user only (no administrator rights, no UAC prompt), into
; %LOCALAPPDATA%\Programs\Armkro, the same folder tools\install.ps1 uses. Browsing data lives in
; %LOCALAPPDATA%\Armkro and is never touched by installing, updating or uninstalling.
; Keep this file ASCII (see CLAUDE.md).

#ifndef AppVersion
  #error Pass /DAppVersion=x.y.z
#endif
#ifndef SourceExe
  #error Pass /DSourceExe=<path to Armkro.exe>
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif
; The product version of Armkro.exe (e.g. 0.6.2+git.0123456789ab). The installer carries the same one, because code
; signing (docs/CODE_SIGNING.md) requires the same product version in every file of a build.
#ifndef ProductVersion
  #define ProductVersion AppVersion
#endif

[Setup]
; Never change AppId: Windows uses it to recognise an installed Armkro when a newer installer runs.
AppId={{12E25334-E292-4FFD-880B-AA15DD35D501}
AppName=Armkro
AppVersion={#AppVersion}
AppVerName=Armkro {#AppVersion}
AppPublisher=Armkro
AppPublisherURL=https://armkro.pages.dev
AppSupportURL=https://armkro.pages.dev
UninstallDisplayName=Armkro
UninstallDisplayIcon={app}\Armkro.exe
VersionInfoVersion={#AppVersion}
VersionInfoProductName=Armkro
VersionInfoProductTextVersion={#ProductVersion}
VersionInfoDescription=Armkro installer
DefaultDirName={localappdata}\Programs\Armkro
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=Armkro-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\..\src\Armkro.App\Assets\armkro.ico
LicenseFile=..\..\LICENSE
; Armkro updates itself in place; the installer closes a running Armkro (asking first) before replacing it.
CloseApplications=yes
RestartApplications=no
SetupLogging=yes

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; DestName: "Armkro.exe"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\Armkro"; Filename: "{app}\Armkro.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\Armkro"; Filename: "{app}\Armkro.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Armkro.exe"; Description: "Start Armkro"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Only what the program itself writes next to Armkro.exe; the browsing data folder is left alone.
Type: files; Name: "{app}\Armkro.previous.exe"

[Code]
// The Microsoft Edge WebView2 Runtime draws the pages. Windows 11 has it; on Windows 10 it may be missing.
function WebView2Installed(): Boolean;
var
  Version: String;
begin
  Result :=
    (RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0')) or
    (RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0'));
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and (not WebView2Installed()) then
    MsgBox('Armkro needs the Microsoft Edge WebView2 Runtime, which was not found on this PC. ' +
      'Armkro offers to open Microsoft''s download page when it starts.', mbInformation, MB_OK);
end;
