<#
.SYNOPSIS
    Runs the startup and tab benchmarks of two Armchro builds (0.4.0 and 0.4.1) in Windows Sandbox with little memory.
.DESCRIPTION
    A throw-away Windows (Windows Sandbox) with -MemoryMB of RAM gets, read-only: the private .NET runtime
    (%LOCALAPPDATA%\Armchro-dev\dotnet10), the benchmark harness, the filter-list snapshot and the release and test
    builds of both versions. tools\sandbox\perf-in-sandbox.ps1 then runs startup (first start, normal start, first
    start after an update) and the 1, 5 and 10 tab scenario in alternating rounds and writes the results to
    dist\sandbox-perf\<time> on this PC. Closing the sandbox discards everything inside it.

    The sandbox is a virtual machine with a virtual GPU: compare the two versions inside it, not its numbers with
    the host's. -InstallWebView2 lets the sandbox download Microsoft's WebView2 Runtime bootstrapper (the sandbox has
    no runtime of its own); ask the user first.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\sandbox-perf.ps1 -InstallWebView2
#>
[CmdletBinding()]
param(
    [int]$MemoryMB = 3072,
    [int]$Rounds = 2,
    [switch]$InstallWebView2,
    [int]$TimeoutMinutes = 150,
    [string]$Perf = (Join-Path $env:LOCALAPPDATA 'Armchro-dev\perf'),
    [string]$Dotnet = (Join-Path $env:LOCALAPPDATA 'Armchro-dev\dotnet10')
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$sandboxExe = Join-Path $env:windir 'System32\WindowsSandbox.exe'
if (-not (Test-Path $sandboxExe)) { throw 'Windows Sandbox is not available.' }
if (Get-Process WindowsSandboxClient, WindowsSandbox -ErrorAction SilentlyContinue) { throw 'Windows Sandbox is already running; close it first.' }

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$work = Join-Path $root "dist\sandbox-perf\$stamp"
$inputDir = Join-Path $work 'ArmchroPerfInput'
$results = Join-Path $work 'ArmchroPerfResults'
New-Item -ItemType Directory -Force $inputDir, $results | Out-Null

# Everything the sandbox needs, copied so the mapped folder holds nothing else of this PC.
robocopy $Dotnet (Join-Path $inputDir 'dotnet') /E /NFL /NDL /NJH /NJS /NP /XD sdk packs templates sdk-manifests | Out-Null
robocopy (Join-Path $root 'tests\Armchro.Perf\bin\Release\net10.0-windows') (Join-Path $inputDir 'harness') /E /NFL /NDL /NJH /NJS /NP | Out-Null
robocopy (Join-Path $Perf 'fixtures') (Join-Path $inputDir 'fixtures') /E /NFL /NDL /NJH /NJS /NP | Out-Null
foreach ($v in @(@('v040', '0.4.0'), @('v041', '0.4.1'))) {
    robocopy (Join-Path $Perf "builds\$($v[1])-release") (Join-Path $inputDir "$($v[0])\release") /E /NFL /NDL /NJH /NJS /NP | Out-Null
    robocopy (Join-Path $Perf "builds\$($v[1])-hooks") (Join-Path $inputDir "$($v[0])\hooks") /E /NFL /NDL /NJH /NJS /NP | Out-Null
}

Copy-Item (Join-Path $PSScriptRoot 'sandbox\perf-in-sandbox.ps1') $inputDir
Set-Content (Join-Path $inputDir 'rounds.txt') $Rounds
if ($InstallWebView2) { Set-Content (Join-Path $inputDir 'install-webview2.txt') 'requested by sandbox-perf.ps1 -InstallWebView2' }

$escape = { param($s) [Security.SecurityElement]::Escape($s) }
$wsb = @"
<Configuration>
  <Networking>$(if ($InstallWebView2) { 'Enable' } else { 'Disable' })</Networking>
  <MemoryInMB>$MemoryMB</MemoryInMB>
  <MappedFolders>
    <MappedFolder>
      <HostFolder>$(& $escape $inputDir)</HostFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
    <MappedFolder>
      <HostFolder>$(& $escape $results)</HostFolder>
      <ReadOnly>false</ReadOnly>
    </MappedFolder>
  </MappedFolders>
  <LogonCommand>
    <Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Users\WDAGUtilityAccount\Desktop\ArmchroPerfInput\perf-in-sandbox.ps1</Command>
  </LogonCommand>
</Configuration>
"@
$wsbPath = Join-Path $work 'armchro-perf.wsb'
[IO.File]::WriteAllText($wsbPath, $wsb, (New-Object Text.UTF8Encoding($false)))
Write-Host "Results: $results"
Start-Process $wsbPath

$deadline = (Get-Date).AddMinutes($TimeoutMinutes)
while (-not (Test-Path (Join-Path $results 'done.txt'))) {
    if ((Get-Date) -gt $deadline) { Write-Warning "No result after $TimeoutMinutes minutes; see $results\log.txt."; exit 1 }
    Start-Sleep -Seconds 10
}

Get-Content (Join-Path $results 'log.txt') | Select-String -Pattern 'Sandbox:|WebView2|round|startup:|done'
Get-Process WindowsSandboxClient, WindowsSandbox -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Write-Host 'Sandbox closed (everything inside it was discarded).'
