<#
.SYNOPSIS
    Runs the clean-Windows installation test of a release package in Windows Sandbox.
.DESCRIPTION
    Windows Sandbox (Windows 10/11 Pro or Enterprise, optional feature "Containers-DisposableClientVM") starts a
    fresh, throw-away Windows. The package and tools\sandbox\clean-install-test.ps1 are mapped into it read-only;
    the test installs Armchro as a user would, starts it twice, uninstalls it, and writes its findings to a mapped
    results folder on this PC (dist\sandbox-results\<time>). Closing the sandbox discards everything inside it.

    -InstallWebView2 lets the test download Microsoft's WebView2 Runtime bootstrapper inside the sandbox (only
    used when the sandbox has no runtime). Without it the test records what a user without the runtime sees.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\sandbox-test.ps1
#>
[CmdletBinding()]
param(
    [string]$Package,
    [switch]$InstallWebView2,
    [int]$TimeoutMinutes = 15,
    [switch]$KeepSandboxOpen
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$sandboxExe = Join-Path $env:windir 'System32\WindowsSandbox.exe'
if (-not (Test-Path $sandboxExe)) {
    throw 'Windows Sandbox is not available. Enable the optional feature "Windows Sandbox" (administrator) and restart Windows.'
}
if (Get-Process WindowsSandboxClient, WindowsSandbox -ErrorAction SilentlyContinue) {
    throw 'Windows Sandbox is already running (only one sandbox can run at a time). Close it first.'
}

if (-not $Package) {
    [xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
    $version = $props.Project.PropertyGroup.Version | Select-Object -First 1
    $Package = Join-Path $root "dist\Armchro-$version-win-x64.zip"
}
$Package = (Resolve-Path $Package).Path
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$work = Join-Path $root "dist\sandbox-results\$stamp"
$packageDir = Join-Path $work 'ArmchroPackage'   # mapped read-only
$resultsDir = Join-Path $work 'ArmchroResults'   # mapped writable
New-Item -ItemType Directory -Force $packageDir, $resultsDir | Out-Null
Copy-Item $Package $packageDir
Copy-Item (Join-Path $PSScriptRoot 'sandbox\clean-install-test.ps1') $packageDir
if ($InstallWebView2) { Set-Content (Join-Path $packageDir 'install-webview2.txt') 'requested by sandbox-test.ps1 -InstallWebView2' }

# Mapped folders appear on the sandbox user's desktop under their own names.
$escape = { param($s) [Security.SecurityElement]::Escape($s) }
$wsb = @"
<Configuration>
  <Networking>Enable</Networking>
  <MemoryInMB>4096</MemoryInMB>
  <MappedFolders>
    <MappedFolder>
      <HostFolder>$(& $escape $packageDir)</HostFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
    <MappedFolder>
      <HostFolder>$(& $escape $resultsDir)</HostFolder>
      <ReadOnly>false</ReadOnly>
    </MappedFolder>
  </MappedFolders>
  <LogonCommand>
    <Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Users\WDAGUtilityAccount\Desktop\ArmchroPackage\clean-install-test.ps1</Command>
  </LogonCommand>
</Configuration>
"@
$wsbPath = Join-Path $work 'armchro-clean-test.wsb'
[IO.File]::WriteAllText($wsbPath, $wsb, (New-Object Text.UTF8Encoding($false)))

Write-Host "Package:  $Package"
Write-Host "SHA-256:  $((Get-FileHash $Package -Algorithm SHA256).Hash)"
Write-Host "Results:  $resultsDir"
Write-Host 'Starting Windows Sandbox (the test runs by itself; please do not use the sandbox window meanwhile)...'
Start-Process $wsbPath

$deadline = (Get-Date).AddMinutes($TimeoutMinutes)
while (-not (Test-Path (Join-Path $resultsDir 'done.txt'))) {
    if ((Get-Date) -gt $deadline) { Write-Warning "No result after $TimeoutMinutes minutes. Look at $resultsDir\log.txt and the sandbox window."; exit 1 }
    Start-Sleep -Seconds 5
}

Get-Content (Join-Path $resultsDir 'log.txt')
Write-Host ''
Get-Content (Join-Path $resultsDir 'summary.json')
if (-not $KeepSandboxOpen) {
    Get-Process WindowsSandboxClient, WindowsSandbox -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Write-Host 'Sandbox closed (everything inside it was discarded).'
}
