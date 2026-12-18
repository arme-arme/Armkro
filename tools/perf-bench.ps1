<#
.SYNOPSIS
    Runs Armchro's performance benchmarks (tests/Armchro.Perf) for one or two builds under identical conditions.
.DESCRIPTION
    Every run uses a fresh temporary data folder, the same four filter lists (a fixed snapshot in -Fixture, made once
    with -PrepareFixture) and the same synthetic local web sites, so results can be compared between versions.

    Startup is measured on release builds (Armchro.exe from a release zip or `dotnet publish -c Release`). Everything
    else needs a test build with the automation pipe:
        dotnet publish src/Armchro.App -c Release -p:ArmchroTestHooks=true -o <folder>
    (a test build of an older version is built the same way from its sources).

    Close nothing: each run starts and closes only its own Armchro processes. Leave the PC otherwise idle while it runs;
    the full set takes about 4.5 hours per pair of builds (startup ~5 min, suite ~30 min, idle 30 min, browse 60 min each).
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\perf-bench.ps1 -PrepareFixture -HooksExe D:\builds\0.4.0-hooks\Armchro.exe
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\perf-bench.ps1 -Label v040 -ReleaseExe D:\builds\0.4.0\Armchro.exe -HooksExe D:\builds\0.4.0-hooks\Armchro.exe -Scenarios tabs,cpu
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\perf-bench.ps1 -Label v040 -CoreDll src\Armchro.Core\bin\Release\net10.0-windows\Armchro.Core.dll
#>
[CmdletBinding()]
param(
    [string]$Label = 'run',
    [string]$ReleaseExe,
    [string]$HooksExe,
    [string]$CoreDll,
    [string]$Scenarios = 'tabs,profiles,sleep,cpu,lowmem,churn',
    [int]$IdleMinutes = 30,
    [int]$BrowseMinutes = 60,
    [string]$Out = (Join-Path (Split-Path -Parent $PSScriptRoot) 'benchmarks\perf'),
    [string]$Fixture = (Join-Path $env:LOCALAPPDATA 'Armchro-dev\perf\fixtures'),
    [switch]$PrepareFixture
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
dotnet build (Join-Path $root 'tests\Armchro.Perf') -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'The benchmark project did not build.' }
$harness = Join-Path $root 'tests\Armchro.Perf\bin\Release\net10.0-windows\Armchro.Perf.dll'

if ($PrepareFixture) {
    if (-not $HooksExe) { throw '-PrepareFixture needs -HooksExe (Armchro downloads its lists once, as on a first start).' }
    dotnet $harness prepare-fixture --exe $HooksExe --fixture $Fixture
    return
}

foreach ($id in 'easylist', 'easyprivacy', 'urlhaus', 'phishing') {
    if (-not (Test-Path (Join-Path $Fixture "$id.txt"))) { throw "The list snapshot is missing ($Fixture); run with -PrepareFixture first." }
}

New-Item -ItemType Directory -Force $Out | Out-Null
if ($CoreDll) {
    dotnet $harness filters --core $CoreDll --label $Label --out $Out --fixture $Fixture
}

if ($ReleaseExe) {
    dotnet $harness startup --exe $ReleaseExe --label $Label --out $Out --fixture $Fixture --cold 3 --warm 5 --restore 3
}

if ($HooksExe) {
    $list = $Scenarios.Replace('idle', '').Replace('browse', '').Split(',', [StringSplitOptions]::RemoveEmptyEntries) -join ','
    if ($list) {
        dotnet $harness suite --exe $HooksExe --label $Label --out $Out --fixture $Fixture --scenarios $list
    }

    if ($Scenarios -match 'idle') {
        dotnet $harness suite --exe $HooksExe --label $Label --out $Out --fixture $Fixture --scenarios idle --idle-minutes $IdleMinutes
    }

    if ($Scenarios -match 'browse') {
        dotnet $harness suite --exe $HooksExe --label $Label --out $Out --fixture $Fixture --scenarios browse --browse-minutes $BrowseMinutes
    }
}

Write-Host "Results: $Out\$Label-*.json"
