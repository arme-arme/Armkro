<#
.SYNOPSIS
    Breaks down the memory and CPU of a running Armchro instance by process role.
.DESCRIPTION
    Lists Armchro.exe and every msedgewebview2.exe process whose user data folder lies under the given
    Armchro data folder, classifies them (browser, renderer, GPU, network/storage/audio utilities, crashpad)
    and samples CPU over a short interval.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\process-report.ps1
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\process-report.ps1 -DataDir D:\armchro-test -SampleSeconds 10
#>
[CmdletBinding()]
param(
    [string]$DataDir = (Join-Path $env:LOCALAPPDATA 'Armchro'),
    [int]$SampleSeconds = 5,
    [switch]$Detail,
    # Engine executables to include; add chrome.exe or msedge.exe to break down another browser started
    # with --user-data-dir under DataDir.
    [string[]]$EngineNames = @('msedgewebview2.exe')
)

$ErrorActionPreference = 'Stop'

function Get-Role([string]$commandLine) {
    if ($commandLine -notmatch '--type=([\w-]+)') { return 'browser' }
    $type = $Matches[1]
    if ($type -eq 'utility' -and $commandLine -match '--utility-sub-type=([\w.]+)') {
        return 'utility: ' + ($Matches[1] -replace '\.mojom\.', ' ' -replace 'Service$', '')
    }
    if ($type -eq 'renderer' -and $commandLine -match '--extension-process') { return 'renderer (extension)' }
    return $type
}

$cim = Get-CimInstance Win32_Process | Where-Object {
    ($_.Name -eq 'Armchro.exe' -and $EngineNames -contains 'msedgewebview2.exe') -or
    ($EngineNames -contains $_.Name -and $_.CommandLine -and $_.CommandLine.IndexOf($DataDir, [StringComparison]::OrdinalIgnoreCase) -ge 0)
}

$rows = foreach ($c in $cim) {
    $p = Get-Process -Id $c.ProcessId -ErrorAction SilentlyContinue
    if (-not $p) { continue }
    [pscustomobject]@{
        Pid       = $p.Id
        Role      = if ($c.Name -eq 'Armchro.exe') { 'Armchro UI (.NET/WPF)' } else { Get-Role $c.CommandLine }
        CpuStart  = $p.TotalProcessorTime
        Process   = $p
    }
}

Start-Sleep -Seconds $SampleSeconds
$cores = [Environment]::ProcessorCount
$report = foreach ($r in $rows) {
    $r.Process.Refresh()
    if ($r.Process.HasExited) { continue }
    [pscustomobject]@{
        Pid        = $r.Pid
        Role       = $r.Role
        PrivateMB  = [Math]::Round($r.Process.PrivateMemorySize64 / 1MB, 1)
        WorkingMB  = [Math]::Round($r.Process.WorkingSet64 / 1MB, 1)
        CpuPercent = [Math]::Round(($r.Process.TotalProcessorTime - $r.CpuStart).TotalMilliseconds / ($SampleSeconds * 1000) / $cores * 100, 2)
        Threads    = $r.Process.Threads.Count
    }
}

if ($Detail) {
    $report | Sort-Object Role, Pid | Format-Table -AutoSize
}

$report | Group-Object Role | ForEach-Object {
    [pscustomobject]@{
        Role       = $_.Name
        Count      = $_.Count
        PrivateMB  = [Math]::Round(($_.Group | Measure-Object PrivateMB -Sum).Sum, 1)
        WorkingMB  = [Math]::Round(($_.Group | Measure-Object WorkingMB -Sum).Sum, 1)
        CpuPercent = [Math]::Round(($_.Group | Measure-Object CpuPercent -Sum).Sum, 2)
    }
} | Sort-Object PrivateMB -Descending | Format-Table -AutoSize

"TOTAL: {0} processes, private {1:N1} MB, working set {2:N1} MB, CPU {3:N2}% over {4} s" -f `
    @($report).Count, ($report | Measure-Object PrivateMB -Sum).Sum, ($report | Measure-Object WorkingMB -Sum).Sum, `
    ($report | Measure-Object CpuPercent -Sum).Sum, $SampleSeconds
