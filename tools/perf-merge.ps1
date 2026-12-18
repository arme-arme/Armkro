<#
.SYNOPSIS
    Merges several rounds of benchmark results (tools\perf-bench.ps1) into one set: the median of every number.
.DESCRIPTION
    Single runs of the scenario suite vary from run to run (for example the time to open 10 tabs varied by about
    15% between two runs of the same build). Running the same builds several times, alternating their order, and
    comparing the medians shows which differences are real.

    For every result file present in all rounds, each number becomes the median of the rounds. Startup files are
    merged by putting all launches together and taking the medians of all of them. The rounds are also summarized in
    spread.md (lowest, median and highest value of the measurements most affected by noise).
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\perf-merge.ps1 -Rounds r1,r2,r3 -Out merged
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string[]]$Rounds,
    [Parameter(Mandatory)] [string]$Out
)

$ErrorActionPreference = 'Stop'
# powershell -File passes "a,b" as one string.
$Rounds = @($Rounds | ForEach-Object { $_ -split ',' } | Where-Object { $_ })

function Get-Median([double[]]$values) {
    $sorted = @($values | Sort-Object)
    $n = $sorted.Count
    if ($n -eq 0) { return $null }
    if ($n % 2) { return $sorted[($n - 1) / 2] }
    return ($sorted[$n / 2 - 1] + $sorted[$n / 2]) / 2
}

function Test-Number($value) {
    $value -is [int] -or $value -is [long] -or $value -is [double] -or $value -is [decimal] -or $value -is [single]
}

# Merges the same value from every round (never through the pipeline, which would unroll arrays).
function Merge-Values([System.Collections.Generic.List[object]]$items) {
    $first = $items[0]
    if ($null -eq $first) { return $null }
    if (Test-Number $first) {
        $numbers = [System.Collections.Generic.List[double]]::new()
        foreach ($item in $items) { if ($null -ne $item) { $numbers.Add([double]$item) } }
        # 3 decimals: some CPU values are below 0.1% (rounding to 1 decimal turned 0.046% into 0).
        return [math]::Round((Get-Median $numbers.ToArray()), 3)
    }

    if ($first -is [string] -or $first -is [bool]) { return $first }
    if ($first -is [System.Array]) {
        foreach ($item in $items) { if ($item.Count -ne $first.Count) { return , $first } }
        $merged = [System.Collections.Generic.List[object]]::new()
        for ($i = 0; $i -lt $first.Count; $i++) {
            $column = [System.Collections.Generic.List[object]]::new()
            foreach ($item in $items) { $column.Add($item[$i]) }
            $merged.Add((Merge-Values $column))
        }

        return , $merged.ToArray()
    }

    $result = [ordered]@{}
    foreach ($property in $first.PSObject.Properties) {
        $column = [System.Collections.Generic.List[object]]::new()
        foreach ($item in $items) { $column.Add($item.($property.Name)) }
        $result[$property.Name] = Merge-Values $column
    }

    return [pscustomobject]$result
}

New-Item -ItemType Directory -Force $Out | Out-Null
$names = Get-ChildItem $Rounds[0] -Filter '*.json' | ForEach-Object Name
foreach ($name in $names) {
    $all = [System.Collections.Generic.List[object]]::new()
    foreach ($round in $Rounds) {
        $file = Join-Path $round $name
        if (Test-Path $file) { $all.Add((Get-Content $file -Raw | ConvertFrom-Json)) }
    }

    if ($all.Count -ne $Rounds.Count) {
        Write-Warning "$name is missing in some rounds; skipped."
        continue
    }

    $merged = Merge-Values $all
    if ($name -like '*-startup.json') {
        foreach ($kind in 'cold', 'warm', 'restore5', 'update') {
            $runs = [System.Collections.Generic.List[object]]::new()
            foreach ($round in $all) { foreach ($run in $round.$kind) { $runs.Add($run) } }
            if ($runs.Count -eq 0) { continue } # results from before 0.4.1 have no "update" starts
            $merged.$kind = $runs.ToArray()
            $merged."${kind}WindowMedianMs" = Get-Median @($runs | ForEach-Object { [double]$_.windowMs })
            $merged."${kind}FirstPageMedianMs" = Get-Median @($runs | ForEach-Object { [double]$_.marks.'first page loaded' })
            $merged."${kind}UiPrivateMedianMB" = Get-Median @($runs | ForEach-Object { [double]$_.uiPrivateMB })
        }
    }

    $merged | Add-Member -Force -NotePropertyName rounds -NotePropertyValue $Rounds.Count
    $merged | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $Out $name) -Encoding UTF8
}

# The spread between rounds of the values that vary most from run to run.
$checks = [ordered]@{
    'tabs'    = [ordered]@{ '1 tab: time to open and load' = { $_.tabs1.openAllMs }; '5 tabs: time to open and load' = { $_.tabs5.openAllMs }; '10 tabs: time to open and load' = { $_.tabs10.openAllMs }; '10 tabs: private memory, all processes' = { $_.tabs10.measurement.privateMB }; '10 tabs: GPU process private memory' = { $_.tabs10.measurement.byRole.gpu.privateMB } }
    'cpu'     = [ordered]@{ 'Browsing: Armchro.exe CPU %' = { $_.browsing.uiCpuPercent }; 'Browsing: all processes CPU %' = { $_.browsing.cpuPercent }; 'Tab switching: Armchro.exe CPU %' = { $_.tabSwitching.uiCpuPercent }; 'Download: Armchro.exe CPU %' = { $_.download200MB.uiCpuPercent }; 'Idle 1 tab: Armchro.exe CPU %' = { $_.idleOneTab.uiCpuPercent } }
    'lowmem'  = [ordered]@{ 'Low memory: private memory after the policy' = { $_.after.privateMB }; 'Low memory: GPU process after the policy' = { $_.after.byRole.gpu.privateMB } }
    'churn'   = [ordered]@{ 'Open, load and close (median ms)' = { $_.openLoadCloseMedianMs } }
    'startup' = [ordered]@{ 'First start: window visible (ms)' = { $_.coldWindowMedianMs }; 'First start: first page loaded (ms)' = { $_.coldFirstPageMedianMs }; 'Warm start: window visible (ms)' = { $_.warmWindowMedianMs }; 'Start after an update: window visible (ms)' = { $_.updateWindowMedianMs } }
}

$lines = @('| Measurement | Build | Rounds (in order) | Lowest | Median | Highest |', '|---|---|---|---:|---:|---:|')
$labels = Get-ChildItem $Rounds[0] -Filter '*-tabs.json' | ForEach-Object { $_.Name -replace '-tabs\.json$', '' }
foreach ($scenario in $checks.Keys) {
    foreach ($measure in $checks[$scenario].Keys) {
        foreach ($label in $labels) {
            $values = @()
            foreach ($round in $Rounds) {
                $file = Join-Path $round "$label-$scenario.json"
                if (Test-Path $file) { $values += [double](Get-Content $file -Raw | ConvertFrom-Json | ForEach-Object $checks[$scenario][$measure]) }
            }

            if ($values.Count) {
                $sorted = $values | Sort-Object
                $lines += "| $measure | $label | $($values -join ', ') | $($sorted[0]) | $([math]::Round((Get-Median $values), 3)) | $($sorted[-1]) |"
            }
        }
    }
}

$lines | Set-Content (Join-Path $Out 'spread.md') -Encoding UTF8
Write-Host "Merged $($names.Count) result files from $($Rounds.Count) rounds into $Out"
