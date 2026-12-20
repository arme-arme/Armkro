<#
.SYNOPSIS
    Builds the Windows installer Armkro-Setup-<version>.exe (Inno Setup) from a published Armkro.exe.
.DESCRIPTION
    Run after tools\build-release.ps1, with the same -PublishDir. Writes dist\Armkro-Setup-<version>.exe and its
    .sha256 file. The installer is per-user (no administrator rights) and installs into
    %LOCALAPPDATA%\Programs\Armkro. Unsigned unless a code-signing step (SignPath, see docs/BUILD.md) signs it later.
    Keep this file ASCII: Windows PowerShell 5.1 reads scripts without a BOM as ANSI.
#>
param(
    [Parameter(Mandatory)] [string]$PublishDir,
    [string]$Iscc = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if (-not $Iscc) {
    $Iscc = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 7\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 7\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 7\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe')
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $Iscc) { throw 'Inno Setup (ISCC.exe) not found; install Inno Setup 7 or pass -Iscc.' }

$exe = Join-Path ([IO.Path]::GetFullPath($PublishDir)) 'Armkro.exe'
if (-not (Test-Path $exe)) { throw "Armkro.exe not found in $PublishDir (run tools\build-release.ps1 -PublishDir first)." }

[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = $props.Project.PropertyGroup.Version | Select-Object -First 1
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null

& $Iscc "/DAppVersion=$version" "/DSourceExe=$exe" "/DOutputDir=$dist" (Join-Path $root 'tools\installer\armkro.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed ($LASTEXITCODE)." }

$setup = Join-Path $dist "Armkro-Setup-$version.exe"
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash
"$hash  $(Split-Path $setup -Leaf)" | Set-Content -Encoding ascii "$setup.sha256"
$signature = (Get-AuthenticodeSignature $setup).Status
Write-Host "Installer: $setup ($([math]::Round((Get-Item $setup).Length / 1MB, 1)) MB, signature: $signature)"
Write-Host "SHA-256:   $hash"
if ($signature -ne 'Valid') { Write-Host 'UNSIGNED INSTALLER: say so wherever it is published.' -ForegroundColor Yellow }
