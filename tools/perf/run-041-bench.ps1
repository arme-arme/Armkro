# 0.4.0 versus 0.4.1: startup (first start of a new profile, normal start, 5 restored tabs, first start after an
# update) and the scenario suite (first page, memory, tabs, profiles, sleep, CPU, low memory, open/close), three rounds
# per version in alternating order. Nothing else should run meanwhile. Run only when the user says the PC is free.
$ErrorActionPreference = 'Continue'
Set-Location C:\Armchro
$perf = "$env:LOCALAPPDATA\Armchro-dev\perf"
$root = "$perf\results\041\bench"
New-Item -ItemType Directory -Force $root | Out-Null
$h = 'tests\Armchro.Perf\bin\Release\net10.0-windows\Armchro.Perf.dll'
$log = "$root\run.log"
function Step($name, [string[]]$arguments) {
    "$(Get-Date -Format s) START $name" | Add-Content $log
    & dotnet $h @arguments 2>&1 | Add-Content $log
    "$(Get-Date -Format s) END $name (exit $LASTEXITCODE)" | Add-Content $log
}

function Version($round, $label, $dir) {
    $out = "$root\$round"
    New-Item -ItemType Directory -Force $out | Out-Null
    Step "$round startup $label" @('startup', '--exe', "$perf\builds\$dir-release\Armchro.exe", '--label', $label, '--out', $out, '--cold', '3', '--warm', '5', '--restore', '3', '--update', '3')
    Step "$round suite $label" @('suite', '--exe', "$perf\builds\$dir-hooks\Armchro.exe", '--label', $label, '--out', $out, '--scenarios', 'tabs,profiles,sleep,cpu,lowmem,churn')
}

Version 'r1' 'v041' '0.4.1'
Version 'r1' 'v040' '0.4.0'
Version 'r2' 'v040' '0.4.0'
Version 'r2' 'v041' '0.4.1'
Version 'r3' 'v041' '0.4.1'
Version 'r3' 'v040' '0.4.0'
"$(Get-Date -Format s) ALL DONE" | Add-Content $log
