<#
.SYNOPSIS
    Installs or updates Armchro for the current Windows user (no administrator rights needed).
.DESCRIPTION
    Before anything is changed:
      * the files it installs (Armchro.exe, install.ps1, uninstall.ps1) are checked against SHA256SUMS.txt (a damaged or modified package is refused; SHA256SUMS.txt also lists the documents);
      * the digital signature of Armchro.exe is checked: a broken signature is refused, an unsigned build is
        reported (verify the package's SHA-256 against the release page in that case), and an update may not
        replace a signed installation with an unsigned or differently signed one;
      * a running Armchro from the install folder, or a downgrade, stops the installation.
    The new version is copied next to the old one, verified, and swapped in; the previous version is kept as
    Armchro.previous.exe so that -Rollback can restore it. If any step fails, the previous version is restored.
    Browsing data lives separately in %LOCALAPPDATA%\Armchro and is never touched.
    Last, it checks that the browser engine (Microsoft Edge WebView2 Runtime) is really present, its program files
    and not only its registry entry, and says clearly if Armchro cannot start yet.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File install.ps1
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File install.ps1 -Rollback
#>
[CmdletBinding()]
param(
    [switch]$DesktopShortcut,
    # Put the previous version back (kept from the last update).
    [switch]$Rollback,
    # Install even if the installed version is newer.
    [switch]$AllowDowngrade,
    # Allow replacing a signed installation with a build signed by someone else or not signed at all.
    [switch]$AllowSignerChange,
    # Locations (overridable for testing in a sandbox).
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\Armchro'),
    [string]$ShortcutsDir = [Environment]::GetFolderPath('Programs'),
    [string]$DesktopDir = [Environment]::GetFolderPath('Desktop'),
    [string]$RegistryRoot = 'HKCU:\Software\Microsoft\Windows\CurrentVersion',
    # Where Windows records the browser engine (overridable for testing).
    [string[]]$RuntimeRegistryKeys = @(
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}',
        'HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}',
        'HKCU:\Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
    )
)

$ErrorActionPreference = 'Stop'
$packageDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $InstallDir 'Armchro.exe'
$previous = Join-Path $InstallDir 'Armchro.previous.exe'
$record = Join-Path $InstallDir 'install.json'
$uninstallKey = Join-Path $RegistryRoot 'Uninstall\ArmchroBrowser'

function Fail([string]$message) {
    Write-Host $message -ForegroundColor Red
    exit 1
}

function Get-RunningFromInstallDir {
    $full = [IO.Path]::GetFullPath($exe)
    @(Get-Process -ErrorAction SilentlyContinue | Where-Object {
        try { $_.Path -and [IO.Path]::GetFullPath($_.Path) -ieq $full -or ($_.Path -and [IO.Path]::GetFullPath($_.Path) -ieq [IO.Path]::GetFullPath($previous)) } catch { $false }
    })
}

function Get-Version([string]$path) {
    $v = (Get-Item -LiteralPath $path).VersionInfo
    try { [version]('{0}.{1}.{2}' -f $v.FileMajorPart, $v.FileMinorPart, $v.FileBuildPart) } catch { [version]'0.0.0' }
}

function Get-Signer([string]$path) {
    $sig = Get-AuthenticodeSignature -LiteralPath $path
    [pscustomobject]@{
        Status  = [string]$sig.Status
        Subject = if ($sig.SignerCertificate) { $sig.SignerCertificate.Subject } else { $null }
        Thumb   = if ($sig.SignerCertificate) { $sig.SignerCertificate.Thumbprint } else { $null }
    }
}

function Set-Registration([string]$version) {
    New-Item -Path $uninstallKey -Force | Out-Null
    Set-ItemProperty $uninstallKey -Name DisplayName -Value 'Armchro Browser'
    Set-ItemProperty $uninstallKey -Name DisplayVersion -Value $version
    Set-ItemProperty $uninstallKey -Name Publisher -Value 'Armchro'
    Set-ItemProperty $uninstallKey -Name DisplayIcon -Value "$exe,0"
    Set-ItemProperty $uninstallKey -Name InstallLocation -Value $InstallDir
    Set-ItemProperty $uninstallKey -Name UninstallString -Value "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$InstallDir\uninstall.ps1`""
    Set-ItemProperty $uninstallKey -Name NoModify -Value 1 -Type DWord
    Set-ItemProperty $uninstallKey -Name NoRepair -Value 1 -Type DWord
    Set-ItemProperty $uninstallKey -Name EstimatedSize -Value ([int]((Get-Item $exe).Length / 1KB)) -Type DWord
}

function Write-Record([string]$version, [string]$hash, $signer) {
    [ordered]@{
        version   = $version
        sha256    = $hash
        signature = $signer.Status
        signer    = $signer.Subject
        thumbprint = $signer.Thumb
        installed = (Get-Date).ToString('o')
    } | ConvertTo-Json | Set-Content -LiteralPath $record -Encoding UTF8
}

if ((Get-RunningFromInstallDir).Count -gt 0) { Fail 'Armchro is running from the installation folder. Close it and run the installer again.' }

# ----------------------------------------------------------------- rollback
if ($Rollback) {
    if (-not (Test-Path -LiteralPath $previous)) { Fail 'There is no previous version to roll back to.' }
    $current = Join-Path $InstallDir 'Armchro.rollback-swap.exe'
    Move-Item -LiteralPath $exe -Destination $current -Force
    try {
        Move-Item -LiteralPath $previous -Destination $exe -Force
        Move-Item -LiteralPath $current -Destination $previous -Force
    } catch {
        Move-Item -LiteralPath $current -Destination $exe -Force
        Fail "Rollback failed and was undone: $($_.Exception.Message)"
    }

    $version = (Get-Version $exe).ToString()
    Set-Registration $version
    Write-Record $version (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash (Get-Signer $exe)
    Write-Host "Rolled back to Armchro $version. The version you rolled back from is kept as Armchro.previous.exe." -ForegroundColor Green
    exit 0
}

# ----------------------------------------------------------------- integrity of the package
$source = Join-Path $packageDir 'Armchro.exe'
$sums = Join-Path $packageDir 'SHA256SUMS.txt'
if (-not (Test-Path -LiteralPath $source)) { Fail "Armchro.exe was not found next to install.ps1 ($packageDir)." }
if (-not (Test-Path -LiteralPath $sums)) { Fail 'SHA256SUMS.txt is missing: the package is incomplete. Download it again.' }

$expected = @{}
foreach ($line in Get-Content -LiteralPath $sums) {
    if ($line -match '^([0-9a-fA-F]{64})\s+\*?(.+)$') { $expected[$Matches[2].Trim()] = $Matches[1].ToUpperInvariant() }
}
foreach ($name in 'Armchro.exe', 'install.ps1', 'uninstall.ps1') {
    $file = Join-Path $packageDir $name
    if (-not $expected.ContainsKey($name)) { Fail "SHA256SUMS.txt has no entry for $name." }
    if (-not (Test-Path -LiteralPath $file)) { Fail "$name is missing from the package." }
    $actual = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    if ($actual -ne $expected[$name]) { Fail "$name does not match SHA256SUMS.txt: the package is damaged or was modified. Nothing was installed." }
}
Write-Host 'Package integrity: Armchro.exe, install.ps1 and uninstall.ps1 match SHA256SUMS.txt.'

# ----------------------------------------------------------------- signature
$newSigner = Get-Signer $source
switch ($newSigner.Status) {
    'Valid' { Write-Host "Digital signature: valid ($($newSigner.Subject))." }
    'NotSigned' {
        Write-Warning ('Armchro.exe is not digitally signed. Only install it if the SHA-256 of the downloaded zip matches the one ' +
            'published on the release page (Get-FileHash <zip> -Algorithm SHA256).')
    }
    default { Fail "The digital signature of Armchro.exe is not valid ($($newSigner.Status)). The file may have been modified. Nothing was installed." }
}

$newVersion = Get-Version $source
if (Test-Path -LiteralPath $exe) {
    try {
        $oldVersion = Get-Version $exe
        $oldSigner = Get-Signer $exe
        # Opening it for reading also proves that nothing holds it exclusively.
        [IO.File]::Open($exe, 'Open', 'Read', 'Read').Dispose()
    } catch {
        Fail "The installed Armchro.exe is in use by another program (for example an antivirus scan). Nothing was changed; try again in a moment. ($($_.Exception.Message))"
    }

    if ($newVersion -lt $oldVersion -and -not $AllowDowngrade) {
        Fail "Armchro $oldVersion is installed; this package is the older $newVersion. Use -Rollback to return to the previous version, or -AllowDowngrade."
    }

    if ($oldSigner.Status -eq 'Valid' -and $newSigner.Thumb -ne $oldSigner.Thumb -and -not $AllowSignerChange) {
        Fail "The installed Armchro is signed by '$($oldSigner.Subject)', this package is $(if ($newSigner.Subject) { "signed by '$($newSigner.Subject)'" } else { 'not signed' }). Refusing to replace it (use -AllowSignerChange if you trust it)."
    }
}

# ----------------------------------------------------------------- install (new copy verified before it replaces anything)
New-Item -ItemType Directory -Force $InstallDir | Out-Null
$staged = Join-Path $InstallDir 'Armchro.exe.new'
Copy-Item -LiteralPath $source -Destination $staged -Force
if ((Get-FileHash -LiteralPath $staged -Algorithm SHA256).Hash -ne $expected['Armchro.exe']) {
    Remove-Item -LiteralPath $staged -Force -ErrorAction SilentlyContinue
    Fail 'The copied file does not match the package (disk error?). Nothing was changed.'
}

$hadPrevious = Test-Path -LiteralPath $exe
$oldPrevious = Join-Path $InstallDir 'Armchro.previous.old'
try {
    if ($hadPrevious) {
        if (Test-Path -LiteralPath $previous) { Move-Item -LiteralPath $previous -Destination $oldPrevious -Force }
        Move-Item -LiteralPath $exe -Destination $previous -Force
    }

    Move-Item -LiteralPath $staged -Destination $exe -Force
    Copy-Item -LiteralPath (Join-Path $packageDir 'uninstall.ps1') -Destination $InstallDir -Force
    Copy-Item -LiteralPath (Join-Path $packageDir 'install.ps1') -Destination $InstallDir -Force
    if (Test-Path -LiteralPath $oldPrevious) { Remove-Item -LiteralPath $oldPrevious -Force }
} catch {
    # Put everything back the way it was.
    $err = $_.Exception.Message
    if (Test-Path -LiteralPath $staged) { Remove-Item -LiteralPath $staged -Force -ErrorAction SilentlyContinue }
    if ($hadPrevious -and (Test-Path -LiteralPath $previous)) {
        if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe -Force -ErrorAction SilentlyContinue }
        Move-Item -LiteralPath $previous -Destination $exe -Force
    }
    if (Test-Path -LiteralPath $oldPrevious) { Move-Item -LiteralPath $oldPrevious -Destination $previous -Force }
    Fail "Installation failed and was undone; the previously installed version is unchanged. ($err)"
}

$shell = New-Object -ComObject WScript.Shell
function New-Shortcut([string]$path, [string]$arguments, [string]$description) {
    $link = $shell.CreateShortcut($path)
    $link.TargetPath = $exe
    $link.Arguments = $arguments
    $link.WorkingDirectory = $InstallDir
    $link.IconLocation = "$exe,0"
    $link.Description = $description
    $link.Save()
}

New-Item -ItemType Directory -Force $ShortcutsDir | Out-Null
New-Shortcut (Join-Path $ShortcutsDir 'Armchro.lnk') '' 'Armchro web browser'
New-Shortcut (Join-Path $ShortcutsDir 'Armchro (private window).lnk') '--private' 'Armchro private window'
if ($DesktopShortcut) { New-Shortcut (Join-Path $DesktopDir 'Armchro.lnk') '' 'Armchro web browser' }

Set-Registration $newVersion.ToString()
Write-Record $newVersion.ToString() $expected['Armchro.exe'] $newSigner

Write-Host "Armchro $newVersion installed to $InstallDir" -ForegroundColor Green
if ($hadPrevious) { Write-Host 'The previous version is kept; run install.ps1 -Rollback to return to it.' }

# The browser engine (Microsoft Edge WebView2 Runtime) is part of Windows 11 and usually comes with Edge on
# Windows 10. A registry entry alone does not prove it is there: Windows Sandbox (measured) and a damaged
# installation list a version whose program files are missing, and Armchro cannot start with that.
function Get-WebView2Runtime {
    $listed = $null
    foreach ($key in $RuntimeRegistryKeys) {
        $entry = Get-ItemProperty -Path $key -ErrorAction SilentlyContinue
        if (-not $entry -or -not $entry.pv -or $entry.pv -eq '0.0.0.0') { continue }
        $bases = @($entry.location,
            "${env:ProgramFiles(x86)}\Microsoft\EdgeWebView\Application",
            "$env:ProgramFiles\Microsoft\EdgeWebView\Application",
            "$env:LOCALAPPDATA\Microsoft\EdgeWebView\Application") | Where-Object { $_ }
        foreach ($base in $bases) {
            if (Test-Path -LiteralPath (Join-Path $base "$($entry.pv)\msedgewebview2.exe")) {
                return [pscustomobject]@{ Version = $entry.pv; Listed = $entry.pv }
            }
        }
        if (-not $listed) { $listed = $entry.pv }
    }
    [pscustomobject]@{ Version = $null; Listed = $listed }
}

# Last, so that it is what the user reads: the installation itself succeeded either way (exit code 0).
$runtime = Get-WebView2Runtime
if ($runtime.Version) {
    Write-Host "Browser engine: Microsoft Edge WebView2 Runtime $($runtime.Version)."
} else {
    $why = if ($runtime.Listed) { "Windows lists version $($runtime.Listed), but its files are missing" } else { 'it is not installed on this PC' }
    Write-Warning ("Armchro cannot start yet. It needs the Microsoft Edge WebView2 Runtime, and $why. Install the Evergreen " +
        'Runtime from Microsoft (https://developer.microsoft.com/microsoft-edge/webview2/), then start Armchro. Until then, ' +
        "starting Armchro only shows a message that offers Microsoft's download page.")
}
exit 0
