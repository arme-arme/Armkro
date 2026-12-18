<#
.SYNOPSIS
    Checks a release Armchro.exe: it must not contain the end-to-end test automation channel.
.DESCRIPTION
    The test build (-p:ArmchroTestHooks=true) adds a local automation pipe (src/Armchro.App/Testing). This script
    searches the published single-file executable for that code's names and strings, in the encodings .NET uses
    (UTF-8 for type and namespace names, UTF-16 for string literals). Exit code 0 = clean, 1 = found.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\verify-release.ps1 -Exe publish\Armchro.exe
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$Exe
)

$ErrorActionPreference = 'Stop'
$bytes = [IO.File]::ReadAllBytes((Resolve-Path $Exe))
$markers = @('ARMCHRO_TEST_PIPE', 'Armchro.App.Testing', 'TestHooks', 'TestCommandAsync', 'ARMCHRO_E2E_')

function Find-Bytes([byte[]]$haystack, [byte[]]$needle) {
    $first = $needle[0]
    $limit = $haystack.Length - $needle.Length
    $i = [Array]::IndexOf($haystack, $first, 0)
    while ($i -ge 0 -and $i -le $limit) {
        $match = $true
        for ($j = 1; $j -lt $needle.Length; $j++) {
            if ($haystack[$i + $j] -ne $needle[$j]) { $match = $false; break }
        }
        if ($match) { return $i }
        $i = [Array]::IndexOf($haystack, $first, $i + 1)
    }
    return -1
}

$found = @()
foreach ($marker in $markers) {
    foreach ($encoding in [Text.Encoding]::UTF8, [Text.Encoding]::Unicode) {
        if ((Find-Bytes $bytes $encoding.GetBytes($marker)) -ge 0) { $found += "$marker ($($encoding.WebName))" }
    }
}

# Sanity check that the search works at all: the release must contain its own normal code.
if ((Find-Bytes $bytes ([Text.Encoding]::UTF8.GetBytes('Armchro.App.Windows'))) -lt 0) {
    Write-Host "Could not find Armchro's own code in $Exe; is it a single-file Armchro build?" -ForegroundColor Red
    exit 1
}

if ($found.Count -gt 0) {
    Write-Host "TEST AUTOMATION FOUND in $Exe : $($found -join ', ')" -ForegroundColor Red
    exit 1
}

Write-Host "Release check passed: no test automation channel in $Exe."
exit 0
