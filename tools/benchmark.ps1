<#
.SYNOPSIS
    Measures startup time, memory and CPU of Armkro, Google Chrome and Microsoft Edge on identical pages.
.DESCRIPTION
    Each browser is started with a fresh, temporary profile (your normal profiles are never touched) and
    the same list of URLs opened as tabs. After a settle period the script sums the private memory and
    working set of every process belonging to that browser instance (identified by the temporary profile
    path on the command line) and samples CPU usage. Results are written to benchmarks\.

    Notes for fair comparisons:
      * Close other heavy programs and run the script on mains power.
      * Armkro blocks ads and trackers by default; Chrome and Edge run with their default settings.
      * Armkro downloads its filter lists about 20 seconds after the first start of a fresh profile;
        the default settle time (45 s) lets that finish before measuring.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\benchmark.ps1
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\benchmark.ps1 -Browsers Armkro,Edge -Urls https://example.com,https://www.wikipedia.org
#>
[CmdletBinding()]
param(
    [string[]]$Browsers = @('Armkro', 'Chrome', 'Edge'),
    [string[]]$Urls = @(
        'https://www.wikipedia.org/',
        'https://github.com/',
        'https://www.bbc.com/news',
        'https://www.theverge.com/',
        'https://www.youtube.com/'
    ),
    [int]$SettleSeconds = 45,
    [int]$SampleSeconds = 30,
    [string]$ArmkroPath
)

$ErrorActionPreference = 'Stop'
# "powershell -File" passes "Armkro,Chrome" as one string; accept comma-separated lists either way.
$Browsers = @($Browsers | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$Urls = @($Urls | ForEach-Object { $_ -split ',(?=\s*[A-Za-z][A-Za-z0-9+.-]*:)' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$repoRoot = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
if (-not $ArmkroPath) { $ArmkroPath = Join-Path $repoRoot 'publish\Armkro.exe' }

$paths = @{
    Armkro = $ArmkroPath
    Chrome  = @("$env:ProgramFiles\Google\Chrome\Application\chrome.exe", "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe", "$env:LOCALAPPDATA\Google\Chrome\Application\chrome.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
    Edge    = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
}

function Get-InstanceProcesses([string]$marker, [int]$rootId = 0) {
    # Every process whose command line contains the temporary profile path (engine processes), plus the
    # launched process itself (Armkro.exe receives its data folder through an environment variable).
    $ids = @(Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -and $_.CommandLine.Contains($marker) } | ForEach-Object { $_.ProcessId })
    if ($rootId -ne 0) { $ids += $rootId }
    $ids | Select-Object -Unique | ForEach-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue } | Where-Object { $_ -and -not $_.HasExited }
}

$results = @()
foreach ($browser in $Browsers) {
    $exe = $paths[$browser]
    if (-not $exe -or -not (Test-Path $exe)) {
        Write-Warning "$browser not found, skipped."
        continue
    }

    $profileDir = Join-Path $env:TEMP ("armkro-bench-" + $browser.ToLower() + "-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory -Force $profileDir | Out-Null
    Write-Host "== $browser ($exe)" -ForegroundColor Cyan

    $sw = [Diagnostics.Stopwatch]::StartNew()
    if ($browser -eq 'Armkro') {
        $env:ARMKRO_DATA_DIR = $profileDir
        $env:ARMCHRO_DATA_DIR = $profileDir
        $process = Start-Process -FilePath $exe -ArgumentList $Urls -PassThru
        Remove-Item Env:\ARMKRO_DATA_DIR
        Remove-Item Env:\ARMCHRO_DATA_DIR -ErrorAction SilentlyContinue
        $marker = $profileDir
    } else {
        $arguments = @("--user-data-dir=`"$profileDir`"", '--no-first-run', '--no-default-browser-check', '--new-window') + $Urls
        $process = Start-Process -FilePath $exe -ArgumentList $arguments -PassThru
        $marker = $profileDir
    }

    # Poll the launched process cheaply every 50 ms. Enumerating all processes (WMI) takes about a second
    # on a busy PC, so it is only a fallback every 2 s for browsers that hand the window to another process.
    $windowSeconds = $null
    $nextFullCheck = 2
    while ($sw.Elapsed.TotalSeconds -lt 60) {
        Start-Sleep -Milliseconds 50
        $process.Refresh()
        if (-not $process.HasExited -and $process.MainWindowHandle -ne 0) {
            $windowSeconds = [Math]::Round($sw.Elapsed.TotalSeconds, 2)
            break
        }
        if ($sw.Elapsed.TotalSeconds -ge $nextFullCheck) {
            $checkedAt = $sw.Elapsed.TotalSeconds
            if (Get-InstanceProcesses $marker | Where-Object { $_.Refresh(); $_.MainWindowHandle -ne 0 }) {
                $windowSeconds = [Math]::Round($checkedAt, 2)
                break
            }
            $nextFullCheck = $sw.Elapsed.TotalSeconds + 2
        }
    }

    Write-Host "  window visible after $windowSeconds s; settling $SettleSeconds s..."
    Start-Sleep -Seconds $SettleSeconds

    $before = @{}
    foreach ($p in Get-InstanceProcesses $marker $process.Id) { $before[$p.Id] = $p.TotalProcessorTime }
    Start-Sleep -Seconds $SampleSeconds
    $procs = @(Get-InstanceProcesses $marker $process.Id)
    $cpuMs = 0
    foreach ($p in $procs) {
        if ($before.ContainsKey($p.Id)) { $cpuMs += ($p.TotalProcessorTime - $before[$p.Id]).TotalMilliseconds }
    }

    $privateMb = [Math]::Round((($procs | Measure-Object PrivateMemorySize64 -Sum).Sum) / 1MB, 1)
    $workingMb = [Math]::Round((($procs | Measure-Object WorkingSet64 -Sum).Sum) / 1MB, 1)
    $cpuPct = [Math]::Round($cpuMs / ($SampleSeconds * 1000) / [Environment]::ProcessorCount * 100, 2)
    $results += [pscustomobject]@{
        Browser          = $browser
        Tabs             = $Urls.Count
        StartupSeconds   = $windowSeconds
        Processes        = $procs.Count
        PrivateMemoryMB  = $privateMb
        WorkingSetMB     = $workingMb
        IdleCpuPercent   = $cpuPct
    }
    Write-Host ("  {0} processes, private {1} MB, working set {2} MB, CPU {3}%" -f $procs.Count, $privateMb, $workingMb, $cpuPct)

    foreach ($p in $procs) { try { $p.CloseMainWindow() | Out-Null } catch { } }
    Start-Sleep -Seconds 3
    foreach ($p in Get-InstanceProcesses $marker $process.Id) { try { Stop-Process -Id $p.Id -Force } catch { } }
    Start-Sleep -Seconds 2
    Remove-Item $profileDir -Recurse -Force -ErrorAction SilentlyContinue
}

$outDir = Join-Path $repoRoot 'benchmarks'
New-Item -ItemType Directory -Force $outDir | Out-Null
$stamp = Get-Date -Format 'yyyy-MM-dd-HHmm'
$csv = Join-Path $outDir "results-$stamp.csv"
$results | Export-Csv $csv -NoTypeInformation
$os = (Get-CimInstance Win32_OperatingSystem).Caption
$cpu = (Get-CimInstance Win32_Processor | Select-Object -First 1).Name
$ram = [Math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB, 1)
$md = @(
    "# Benchmark $stamp", '',
    "- Machine: $cpu, $ram GB RAM, $os",
    "- Pages ($($Urls.Count) tabs): $($Urls -join ', ')",
    "- Settle: $SettleSeconds s, CPU sample: $SampleSeconds s, fresh temporary profiles", '',
    '| Browser | Startup (s) | Processes | Private memory (MB) | Working set (MB) | Idle CPU (%) |',
    '|---|---:|---:|---:|---:|---:|'
) + ($results | ForEach-Object { "| $($_.Browser) | $($_.StartupSeconds) | $($_.Processes) | $($_.PrivateMemoryMB) | $($_.WorkingSetMB) | $($_.IdleCpuPercent) |" })
$md | Set-Content (Join-Path $outDir "results-$stamp.md") -Encoding utf8
$results | Format-Table -AutoSize
Write-Host "Saved $csv"

