# The night run (start only when the user says the PC is free): the end-to-end test that failed while the sandbox
# window was on screen, alone; then the three-round host benchmark; then the 3 GB Windows Sandbox run (downloads
# Microsoft's WebView2 Runtime inside the sandbox, approved by the user). One after the other, never together.
$ErrorActionPreference = 'Continue'
Set-Location C:\Armchro
$perf = "$env:LOCALAPPDATA\Armchro-dev\perf"
$log = "$perf\results\041\night.log"
function Say($t) { "$(Get-Date -Format s) $t" | Add-Content $log }

Say 'single end-to-end test'
dotnet test tests/Armchro.E2E --nologo --filter "FullyQualifiedName~Review_ShowsThePanel_FromABackgroundTabAndFromAClosedTab" --logger "trx;LogFileName=e2e-0.4.1-review-rerun.trx" 2>&1 | Add-Content $log
Say "end-to-end exit $LASTEXITCODE"

Say 'host benchmark starts'
if (Test-Path "$perf\results\041\bench") {
    New-Item -ItemType Directory -Force "$perf\results\041\bench-old" | Out-Null
    Move-Item "$perf\results\041\bench" "$perf\results\041\bench-old\$(Get-Date -Format yyyyMMddHHmmss)"
}

powershell -ExecutionPolicy Bypass -File C:\Armchro\tools\perf\run-041-bench.ps1
Say 'host benchmark done; sandbox starts'
powershell -ExecutionPolicy Bypass -File C:\Armchro\tools\sandbox-perf.ps1 -InstallWebView2 -MemoryMB 3072 -Rounds 2 *>&1 | Add-Content $log
Say 'ALL DONE'

