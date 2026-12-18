<#
.SYNOPSIS
    Removes Armchro for the current user and reports exactly what was removed and what remains.
.DESCRIPTION
    Deletes the program files, shortcuts, the uninstall entry and the "start with Windows" entry (only if it
    points to this installation). Browsing data (profiles, bookmarks, history, cookies) in %LOCALAPPDATA%\Armchro
    is kept unless -RemoveUserData is given; downloaded files are never touched. Every removal is verified:
    if anything could not be deleted, it is listed and the exit code is 1.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File uninstall.ps1
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File uninstall.ps1 -RemoveUserData
#>
[CmdletBinding()]
param(
    [switch]$RemoveUserData,
    # Locations (overridable for testing in a sandbox).
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\Armchro'),
    [string]$ShortcutsDir = [Environment]::GetFolderPath('Programs'),
    [string]$DesktopDir = [Environment]::GetFolderPath('Desktop'),
    [string]$RegistryRoot = 'HKCU:\Software\Microsoft\Windows\CurrentVersion',
    [string]$DataDir = (Join-Path $env:LOCALAPPDATA 'Armchro'),
    [int]$WaitSeconds = 20,
    # Internal: set when the script re-launched itself from a temporary copy.
    [switch]$FromTempCopy
)

$ErrorActionPreference = 'Stop'

# The script may live inside the folder it has to delete: run from a temporary copy instead, so that the
# deletion can happen (and be checked) right now instead of "a few seconds after this window closes".
$self = $MyInvocation.MyCommand.Path
if (-not $FromTempCopy -and $self -and [IO.Path]::GetFullPath($self).StartsWith([IO.Path]::GetFullPath($InstallDir).TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
    $copy = Join-Path $env:TEMP ('armchro-uninstall-' + [guid]::NewGuid().ToString('N') + '.ps1')
    Copy-Item -LiteralPath $self -Destination $copy
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $copy, '-FromTempCopy', '-InstallDir', $InstallDir, '-ShortcutsDir', $ShortcutsDir,
        '-DesktopDir', $DesktopDir, '-RegistryRoot', $RegistryRoot, '-DataDir', $DataDir, '-WaitSeconds', $WaitSeconds)
    if ($RemoveUserData) { $arguments += '-RemoveUserData' }
    & powershell.exe @arguments
    $code = $LASTEXITCODE
    Remove-Item -LiteralPath $copy -Force -ErrorAction SilentlyContinue
    exit $code
}

$exe = Join-Path $InstallDir 'Armchro.exe'
$problems = New-Object System.Collections.Generic.List[string]
$removed = New-Object System.Collections.Generic.List[string]

function Get-ArmchroProcesses {
    # Armchro from this installation, and browser-engine processes working on its data folder.
    $install = [IO.Path]::GetFullPath($InstallDir).TrimEnd('\') + '\'
    $data = [IO.Path]::GetFullPath($DataDir).TrimEnd('\')
    @(Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object {
        ($_.ExecutablePath -and $_.ExecutablePath.StartsWith($install, [StringComparison]::OrdinalIgnoreCase)) -or
        ($_.Name -eq 'msedgewebview2.exe' -and $_.CommandLine -and $_.CommandLine.IndexOf($data, [StringComparison]::OrdinalIgnoreCase) -ge 0)
    })
}

function Remove-Verified([string]$path, [string]$what) {
    if (-not (Test-Path -LiteralPath $path)) { return }
    for ($i = 0; $i -lt 10; $i++) {
        try { Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction Stop } catch { }
        if (-not (Test-Path -LiteralPath $path)) { $removed.Add($what); return }
        Start-Sleep -Milliseconds 500
    }

    $left = @(Get-ChildItem -LiteralPath $path -Recurse -Force -File -ErrorAction SilentlyContinue | Select-Object -First 5 | ForEach-Object { $_.FullName })
    if ($left.Count -eq 0) { $left = @($path) }
    $problems.Add("$what could not be removed completely, e.g.: $($left -join '; ')")
}

# Wait for Armchro (and its engine) to be closed; never kill it, that could lose the user's tabs.
$deadline = (Get-Date).AddSeconds($WaitSeconds)
while ((Get-ArmchroProcesses).Count -gt 0 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
$running = Get-ArmchroProcesses
if ($running.Count -gt 0) {
    Write-Host ("Armchro is still running ({0} process(es), e.g. {1}). Close it and run the uninstaller again. Nothing was removed." -f $running.Count, $running[0].Name) -ForegroundColor Red
    exit 1
}

# Shortcuts and registry entries.
foreach ($link in @((Join-Path $ShortcutsDir 'Armchro.lnk'), (Join-Path $ShortcutsDir 'Armchro (private window).lnk'), (Join-Path $DesktopDir 'Armchro.lnk'))) {
    Remove-Verified $link ("shortcut " + (Split-Path $link -Leaf))
}

$uninstallKey = Join-Path $RegistryRoot 'Uninstall\ArmchroBrowser'
if (Test-Path $uninstallKey) {
    Remove-Item $uninstallKey -Recurse -Force -ErrorAction SilentlyContinue
    if (Test-Path $uninstallKey) { $problems.Add("registry entry $uninstallKey could not be removed") } else { $removed.Add('Apps & features entry') }
}

$runKey = Join-Path $RegistryRoot 'Run'
$startup = (Get-ItemProperty $runKey -Name 'ArmchroBrowser' -ErrorAction SilentlyContinue).ArmchroBrowser
if ($startup) {
    if ($startup.IndexOf($exe, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
        Remove-ItemProperty $runKey -Name 'ArmchroBrowser' -ErrorAction SilentlyContinue
        if ((Get-ItemProperty $runKey -Name 'ArmchroBrowser' -ErrorAction SilentlyContinue)) { $problems.Add('the "start with Windows" entry could not be removed') } else { $removed.Add('"start with Windows" entry') }
    } else {
        Write-Host "Kept the ""start with Windows"" entry: it belongs to another Armchro copy ($startup)."
    }
}

# Program files.
Remove-Verified $InstallDir "program folder $InstallDir"

# User data, only on request.
if ($RemoveUserData) {
    Remove-Verified $DataDir "user data folder $DataDir"
}

Write-Host ''
foreach ($r in $removed) { Write-Host "Removed: $r" }
if (-not $RemoveUserData -and (Test-Path -LiteralPath $DataDir)) {
    Write-Host "Kept: your profiles and browsing data in $DataDir (delete that folder, or run with -RemoveUserData, to remove them)."
}
Write-Host 'Kept: files you downloaded.'

if ($problems.Count -gt 0) {
    foreach ($p in $problems) { Write-Host "NOT removed: $p" -ForegroundColor Red }
    Write-Host 'Armchro was not removed completely. Close programs that may be using these files and run the uninstaller again.' -ForegroundColor Red
    exit 1
}

Write-Host 'Armchro was removed.' -ForegroundColor Green
exit 0
