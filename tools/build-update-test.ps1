<#
.SYNOPSIS
    Builds the two test programs for tests\Armchro.E2E\UpdateTests.cs: an "installed" version and a newer one.
.DESCRIPTION
    Automatic updates replace the single-file Armchro.exe, so they are tested with release-style builds (with the
    test automation channel; never ship them). Output: tests\.e2e-update\old and tests\.e2e-update\new.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\build-update-test.ps1
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
foreach ($build in @(@('old', '202601010000', '9.0.0'), @('new', '202601010001', '9.0.1'))) {
    dotnet publish src/Armchro.App -c Release -o (Join-Path $root "tests\.e2e-update\$($build[0])") --nologo -v q `
        -p:ArmchroTestHooks=true "-p:ArmchroBuildNumber=$($build[1])" "-p:Version=$($build[2])" "-p:AssemblyVersion=$($build[2]).0"
    if ($LASTEXITCODE -ne 0) { throw "The $($build[0]) test build failed." }
}
Write-Host 'Update test builds are ready in tests\.e2e-update.'
