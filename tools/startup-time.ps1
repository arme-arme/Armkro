<#
.SYNOPSIS
    Measures how long Armchro takes to show its window (warm starts with an existing profile).
.DESCRIPTION
    Starts Armchro.exe several times with about:blank, measures the time until the main window exists,
    reports the private memory of the Armchro process after 4 seconds, and closes it again.
    Armchro must not already be running (a second instance hands over to the first and exits).
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\startup-time.ps1 -DataDir $env:TEMP\armchro-startup
#>
[CmdletBinding()]
param(
    [string]$Exe,
    [int]$Runs = 3,
    [string]$DataDir = (Join-Path $env:TEMP 'armchro-startup-test')
)

$ErrorActionPreference = 'Stop'
if (-not $Exe) { $Exe = Join-Path (Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)) 'publish\Armchro.exe' }
if (Get-Process Armchro -ErrorAction SilentlyContinue) { throw 'Close Armchro first; a running instance would receive the start request instead.' }

$times = @()
$memory = @()
for ($i = 0; $i -lt $Runs; $i++) {
    $env:ARMCHRO_DATA_DIR = $DataDir
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process -FilePath $Exe -ArgumentList 'about:blank' -PassThru
    Remove-Item Env:\ARMCHRO_DATA_DIR
    while ($sw.Elapsed.TotalSeconds -lt 60 -and -not $p.HasExited) {
        Start-Sleep -Milliseconds 50
        $p.Refresh()
        if ($p.MainWindowHandle -ne 0) { break }
    }

    if ($p.HasExited) { throw 'Armchro exited during startup.' }
    $times += [Math]::Round($sw.Elapsed.TotalSeconds, 2)
    Start-Sleep -Seconds 4
    $p.Refresh()
    $memory += [Math]::Round($p.PrivateMemorySize64 / 1MB, 1)
    $p.CloseMainWindow() | Out-Null
    if (-not $p.WaitForExit(15000)) { $p.Kill() }
    Start-Sleep -Seconds 2
}

"Window visible after: {0} s" -f ($times -join ', ')
"Armchro.exe private memory 4 s later: {0} MB" -f ($memory -join ', ')
