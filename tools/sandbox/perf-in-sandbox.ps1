<#
.SYNOPSIS
    Runs inside Windows Sandbox only (started by tools\sandbox-perf.ps1): the startup and tab benchmarks of two
    Armchro builds on a throw-away Windows with little memory. Never run it on your own PC.
#>
$ErrorActionPreference = 'Continue'
$desktop = 'C:\Users\WDAGUtilityAccount\Desktop'
$in = Join-Path $desktop 'ArmchroPerfInput'      # mapped read-only
$out = Join-Path $desktop 'ArmchroPerfResults'   # mapped writable
$log = Join-Path $out 'log.txt'
function Say($text) { "$(Get-Date -Format s) $text" | Add-Content $log }

if ($env:USERNAME -ne 'WDAGUtilityAccount' -or -not (Test-Path $in)) {
    Write-Error 'This script only runs inside Windows Sandbox (tools\sandbox-perf.ps1).'
    exit 1
}

Say "Sandbox: $([math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB, 1)) GB RAM, $([Environment]::ProcessorCount) logical CPUs"

# WebView2 Runtime: the sandbox may have none. Downloaded only when the host asked for it (with the user's consent).
# The sandbox can show a runtime folder without a usable runtime (no version): treated as missing.
$runtime = Get-ChildItem 'C:\Program Files (x86)\Microsoft\EdgeWebView\Application' -Filter msedgewebview2.exe -Recurse -ErrorAction SilentlyContinue | Where-Object { $_.VersionInfo.ProductVersion } | Select-Object -First 1
if (-not $runtime -and (Test-Path (Join-Path $in 'install-webview2.txt'))) {
    Say 'Downloading the WebView2 Runtime bootstrapper from Microsoft...'
    $setup = Join-Path $env:TEMP 'MicrosoftEdgeWebview2Setup.exe'
    Invoke-WebRequest 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' -OutFile $setup -UseBasicParsing
    Start-Process $setup -ArgumentList '/silent', '/install' -Wait
    # The sandbox can show a runtime folder without a usable runtime (no version): treated as missing.
$runtime = Get-ChildItem 'C:\Program Files (x86)\Microsoft\EdgeWebView\Application' -Filter msedgewebview2.exe -Recurse -ErrorAction SilentlyContinue | Where-Object { $_.VersionInfo.ProductVersion } | Select-Object -First 1
}

if (-not $runtime) {
    Say 'No WebView2 Runtime in the sandbox; nothing can be measured.'
    'no runtime' | Set-Content (Join-Path $out 'done.txt')
    exit 1
}

Say "WebView2 Runtime: $($runtime.VersionInfo.ProductVersion)"
$env:DOTNET_ROOT = Join-Path $in 'dotnet'
$dotnet = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
$harness = Join-Path $in 'harness\Armchro.Perf.dll'
$fixture = Join-Path $in 'fixtures'
$rounds = [int](Get-Content (Join-Path $in 'rounds.txt'))
foreach ($r in 1..$rounds) {
    # Alternating order, as on the host.
    $order = if ($r % 2) { 'v041', 'v040' } else { 'v040', 'v041' }
    foreach ($label in $order) {
        $dir = Join-Path $in $label
        Say "round $r $label startup"
        & $dotnet $harness startup --exe "$dir\release\Armchro.exe" --label $label --out "$out\r$r" --fixture $fixture --cold 3 --warm 3 --restore 0 --update 3 2>&1 | Add-Content $log
        Say "round $r $label tabs"
        & $dotnet $harness suite --exe "$dir\hooks\Armchro.exe" --label $label --out "$out\r$r" --fixture $fixture --scenarios tabs 2>&1 | Add-Content $log
    }
}

Say 'done'
'done' | Set-Content (Join-Path $out 'done.txt')

