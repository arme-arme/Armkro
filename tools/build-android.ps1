<#
.SYNOPSIS
    Builds, signs and verifies the Armchro for Android APK.
.DESCRIPTION
    1. Runs the unit tests (the Android app shares Armchro.Core with the Windows app).
    2. Builds src/Armchro.Android in Release (trimmed, ahead-of-time compiled, signed) as one APK for every ABI in
       the project's RuntimeIdentifiers: arm64-v8a (phones), armeabi-v7a (old 32-bit phones), x86_64 (emulator).
    3. Verifies the signature with apksigner, that the APK is not debuggable and that it contains every ABI.
    4. Writes dist\Armchro-<version>-android.apk, its .sha256 file and a manifest.

    Needs a .NET 10 SDK with the "android" workload, the Android SDK (platform 36, build-tools 36) and JDK 17 or 21.
    The signing key stays outside the repository (default %USERPROFILE%\.armchro-signing); never commit it.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\build-android.ps1
#>
[CmdletBinding()]
param(
    [string]$Dotnet = (Join-Path $env:LOCALAPPDATA 'Armchro-dev\dotnet10\dotnet.exe'),
    [string]$AndroidSdk = (Join-Path $env:LOCALAPPDATA 'Android\Sdk'),
    [string]$JavaHome = '',
    [string]$SigningDir = (Join-Path $env:USERPROFILE '.armchro-signing'),
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if (-not (Test-Path $Dotnet)) { throw "No .NET SDK with the Android workload at $Dotnet (see docs/BUILD.md)." }
if (-not (Test-Path $AndroidSdk)) { throw "Android SDK not found at $AndroidSdk." }
if (-not $JavaHome) {
    $JavaHome = @('C:\Program Files\Java\jdk-21*', 'C:\Program Files\Android\Android Studio\jbr', 'C:\Program Files\Microsoft\jdk-21*', 'C:\Program Files\Microsoft\jdk-17*') |
        ForEach-Object { Get-Item $_ -ErrorAction SilentlyContinue } | Where-Object { Test-Path (Join-Path $_.FullName 'bin\javac.exe') } |
        Select-Object -First 1 -ExpandProperty FullName
}
if (-not $JavaHome) { throw 'JDK 17 or 21 not found; pass -JavaHome.' }

$keystore = Join-Path $SigningDir 'armchro-release.keystore'
$passwordFile = Join-Path $SigningDir 'keystore-password.txt'
# apksigner reads "file:" passwords line by line; with one file for both, the key password would be the (missing)
# second line. So the key password has its own file (for a PKCS12 keystore it is the same password).
$keyPasswordFile = Join-Path $SigningDir 'key-password.txt'
if (-not (Test-Path $keystore) -or -not (Test-Path $passwordFile) -or -not (Test-Path $keyPasswordFile)) { throw "Signing key not found in $SigningDir." }

[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = $props.Project.PropertyGroup.Version | Select-Object -First 1
Write-Host "Building Armchro $version for Android" -ForegroundColor Cyan

if (-not $SkipTests) {
    dotnet test tests/Armchro.Tests -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Unit tests failed.' }
}

# Same build identifier as tools/build-release.ps1: the version plus a hash of the exact sources.
$sourceFiles = @(Get-ChildItem (Join-Path $root 'src') -Recurse -File | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }) +
               @(Get-ChildItem (Join-Path $root 'tools') -File -Filter *.ps1) +
               @(Get-Item (Join-Path $root 'Directory.Build.props'), (Join-Path $root 'Armchro.slnx'))
$sourceList = $sourceFiles | ForEach-Object {
    $relative = $_.FullName.Substring($root.Length + 1).Replace('\', '/')
    '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash, $relative
} | Sort-Object { $_.Substring(66) }
$sha = [Security.Cryptography.SHA256]::Create()
$sourceHash = -join ($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($sourceList -join "`n"))) | ForEach-Object { $_.ToString('x2') })
$buildId = "$version+src.$($sourceHash.Substring(0, 12))"
Write-Host "Build identifier: $buildId ($($sourceList.Count) source files)"

$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:JAVA_HOME = $JavaHome
foreach ($dir in @('src\Armchro.Android\bin\Release', 'src\Armchro.Android\obj\Release')) {
    $full = Join-Path $root $dir
    if (Test-Path $full) { Remove-Item $full -Recurse -Force }
}

# One RuntimeIdentifier is passed only to get past an SDK restore problem: trimming without any RuntimeIdentifier
# makes restore look for a Windows Mono runtime pack that does not exist for .NET 10. The Android SDK still builds
# every ABI listed in the project's RuntimeIdentifiers into the one APK (checked below).
& $Dotnet build src/Armchro.Android -c Release -f net10.0-android -p:RuntimeIdentifier=android-arm64 --nologo `
    "-p:AndroidSdkDirectory=$AndroidSdk" "-p:JavaSdkDirectory=$JavaHome" `
    "-p:SourceRevisionId=src.$($sourceHash.Substring(0, 12))" `
    -p:AndroidKeyStore=true "-p:AndroidSigningKeyStore=$keystore" -p:AndroidSigningKeyAlias=armchro `
    "-p:AndroidSigningStorePass=file:$passwordFile" "-p:AndroidSigningKeyPass=file:$keyPasswordFile"
if ($LASTEXITCODE -ne 0) { throw 'Android build failed.' }

$apk = Get-ChildItem (Join-Path $root 'src\Armchro.Android\bin\Release\net10.0-android') -Recurse -Filter '*-Signed.apk' | Select-Object -First 1
if (-not $apk) { throw 'No signed APK was produced.' }

$buildTools = Get-ChildItem (Join-Path $AndroidSdk 'build-tools') -Directory | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
$verify = & (Join-Path $buildTools.FullName 'apksigner.bat') verify --verbose --print-certs $apk.FullName 2>&1
if ($LASTEXITCODE -ne 0) { $verify; throw 'apksigner could not verify the APK signature.' }
$certSha256 = ($verify | Select-String 'certificate SHA-256 digest: (\w+)' | Select-Object -First 1).Matches.Groups[1].Value
$schemes = ($verify | Select-String 'Verified using v(\S+) scheme.*: true' | ForEach-Object { 'v' + $_.Matches.Groups[1].Value }) -join ', '

$badging = & (Join-Path $buildTools.FullName 'aapt2.exe') dump badging $apk.FullName 2>&1
if ($badging -match 'application-debuggable') { throw 'The release APK is debuggable.' }
$package = ($badging | Select-String "package: name='([^']+)' versionCode='(\d+)' versionName='([^']+)'").Matches[0].Groups
$minSdk = ($badging | Select-String "minSdkVersion:'(\d+)'").Matches[0].Groups[1].Value
$targetSdk = ($badging | Select-String "targetSdkVersion:'(\d+)'").Matches[0].Groups[1].Value
$abis = ($badging | Select-String "native-code: (.+)").Matches[0].Groups[1].Value.Replace("'", '')
foreach ($required in 'arm64-v8a', 'armeabi-v7a', 'x86_64') {
    if ($abis -notmatch [regex]::Escape($required)) { throw "The APK has no $required code (found: $abis)." }
}

$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
$target = Join-Path $dist "Armchro-$version-android.apk"
Copy-Item $apk.FullName $target -Force
$hash = (Get-FileHash $target -Algorithm SHA256).Hash
"{0}  {1}" -f $hash, (Split-Path $target -Leaf) | Set-Content "$target.sha256" -Encoding ascii
[ordered]@{
    product           = 'Armchro for Android'
    version           = $version
    buildId           = $buildId
    sourceTreeSha256  = $sourceHash
    apk               = Split-Path $target -Leaf
    apkBytes          = (Get-Item $target).Length
    apkSha256         = $hash
    packageName       = $package[1].Value
    versionCode       = [int]$package[2].Value
    versionName       = $package[3].Value
    minSdk            = [int]$minSdk
    targetSdk         = [int]$targetSdk
    abis              = $abis
    signingCertSha256 = $certSha256
    signatureSchemes  = $schemes
    distribution      = 'Sideload test release; not published on Google Play.'
    built             = (Get-Date).ToString('s')
} | ConvertTo-Json | Set-Content (Join-Path $dist "Armchro-$version-android.manifest.json") -Encoding utf8

Write-Host ''
Write-Host "APK:       $target" -ForegroundColor Green
Write-Host "Build:     $buildId"
Write-Host "Package:   $($package[1].Value) $($package[3].Value) (versionCode $($package[2].Value), Android API $minSdk+, target $targetSdk)"
Write-Host "ABIs:      $abis"
Write-Host ("Size:      {0:N1} MB" -f ((Get-Item $target).Length / 1MB))
Write-Host "SHA-256:   $hash"
Write-Host "Signed by: certificate SHA-256 $certSha256 ($schemes)"
