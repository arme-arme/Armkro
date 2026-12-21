<#
.SYNOPSIS
    Builds, tests and packages an Armkro release.
.DESCRIPTION
    1. Runs the unit tests.
    2. Publishes a self-contained single-file Armkro.exe (no .NET install needed on the target PC).
    3. Creates dist\Armkro-<version>-win-x64.zip containing the exe, the installer scripts and the docs.
    With -ProgramDir, steps 1 and 2 are skipped: the Armkro.exe that the GitHub "Release build" workflow built (and
    SignPath signed, once code signing is set up) is packaged as it is. See docs/CODE_SIGNING.md.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\build-release.ps1
#>
[CmdletBinding()]
param(
    [switch]$SkipTests,
    # Where the program is built. The default is the folder the user's own shortcut opens; use another one to leave it alone.
    [string]$PublishDir,
    # A folder with Armkro.exe and build-info.json from the GitHub "Release build" workflow (artifact
    # armkro-windows-release). Packages that program instead of building one here.
    [string]$ProgramDir
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = $props.Project.PropertyGroup.Version | Select-Object -First 1
Write-Host "Building Armkro $version" -ForegroundColor Cyan

$ciBuild = $null
if ($ProgramDir) {
    $ProgramDir = [IO.Path]::GetFullPath($ProgramDir)
    $ciBuild = Get-Content (Join-Path $ProgramDir 'build-info.json') -Raw | ConvertFrom-Json
    $ciExe = Join-Path $ProgramDir 'Armkro.exe'
    if ($ciBuild.version -ne $version) { throw "The workflow built $($ciBuild.version), this source says $version." }
    if ((Get-Item $ciExe).VersionInfo.ProductVersion -ne $ciBuild.productVersion) { throw 'Armkro.exe does not match build-info.json.' }
    $SkipTests = $true
}

if (-not $SkipTests) {
    dotnet test tests/Armkro.Tests -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Unit tests failed.' }
}

# Build identifier: the version plus a hash of the exact sources it is built from (every file under src\ except
# build output, the installer scripts, Directory.Build.props and the solution). The same sources always give the
# same identifier; it is stamped into Armkro.exe (product version) and the release manifest.
if ($ciBuild) {
    # Built by GitHub Actions from a commit: that commit, not this folder, is the source.
    $sourceList = @(); $sourceHash = ''
    $buildId = $ciBuild.productVersion
    Write-Host "Build identifier: $buildId (GitHub Actions, commit $($ciBuild.commit))"
} else {
$sourceFiles = @(Get-ChildItem (Join-Path $root 'src') -Recurse -File | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }) +
               @(Get-ChildItem (Join-Path $root 'tools') -File -Filter *.ps1) +
               @(Get-Item (Join-Path $root 'Directory.Build.props'), (Join-Path $root 'Armkro.slnx'))
$sourceList = $sourceFiles | ForEach-Object {
    $relative = $_.FullName.Substring($root.Length + 1).Replace('\', '/')
    '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash, $relative
} | Sort-Object { $_.Substring(66) }
$sha = [Security.Cryptography.SHA256]::Create()
$sourceHash = -join ($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($sourceList -join "`n"))) | ForEach-Object { $_.ToString('x2') })
$buildId = "$version+src.$($sourceHash.Substring(0, 12))"
Write-Host "Build identifier: $buildId ($($sourceList.Count) source files)"
}

if ($ciBuild) {
    $publishDir = $ProgramDir
    $buildNumber = [string]$ciBuild.buildNumber
} else {
$publishDir = if ($PublishDir) { [IO.Path]::GetFullPath($PublishDir) } else { Join-Path $root 'publish' }
# UTC build time: automatic updates only ever go to a higher number.
$buildNumber = (Get-Date).ToUniversalTime().ToString('yyyyMMddHHmm')
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
dotnet publish src/Armkro.App -c Release -r win-x64 --self-contained true -o $publishDir --nologo -p:ArmkroTestHooks=false "-p:ArmkroBuildNumber=$buildNumber" "-p:SourceRevisionId=src.$($sourceHash.Substring(0, 12))"
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
}

# A release must never contain the end-to-end test automation channel.
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tools\verify-release.ps1') -Exe (Join-Path $publishDir 'Armkro.exe')
if ($LASTEXITCODE -ne 0) { throw 'The release executable contains test automation code.' }

$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
$stage = Join-Path $dist "Armkro-$version-win-x64"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null

Copy-Item (Join-Path $publishDir 'Armkro.exe') $stage
# WebView2Loader.dll is extracted from the single file at runtime; copy any remaining native files just in case.
Get-ChildItem $publishDir -File | Where-Object { $_.Name -ne 'Armkro.exe' -and $_.Extension -in '.dll' } | Copy-Item -Destination $stage
Copy-Item (Join-Path $root 'tools\install.ps1') $stage
Copy-Item (Join-Path $root 'tools\uninstall.ps1') $stage
Copy-Item (Join-Path $root 'README.md') $stage
Copy-Item (Join-Path $root 'CHANGELOG.md') $stage
Copy-Item (Join-Path $root 'docs\INSTALL.md') $stage
Copy-Item (Join-Path $root 'docs\USER_GUIDE.md') $stage

# Release manifest: what this package is, what it was built from and with, and its signature status as measured
# here (not assumed). Written before SHA256SUMS.txt so the checksums cover it.
$exePath = Join-Path $stage 'Armkro.exe'
$signature = Get-AuthenticodeSignature -FilePath $exePath
$webView2Sdk = ([xml](Get-Content (Join-Path $root 'src\Armkro.App\Armkro.App.csproj'))).Project.ItemGroup.PackageReference |
    Where-Object { $_.Include -eq 'Microsoft.Web.WebView2' } | Select-Object -ExpandProperty Version -First 1
$manifest = [ordered]@{
    product               = 'Armkro'
    version               = $version
    buildId               = $buildId
    buildNumber           = [long]$buildNumber
    builtUtc              = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    signed                = ($signature.Status -eq 'Valid')
    signatureStatus       = [string]$signature.Status
    signatureNotice       = if ($signature.Status -eq 'Valid') { "Signed by $($signature.SignerCertificate.Subject)" } else { 'UNSIGNED BUILD: Armkro.exe has no digital signature. Verify the SHA-256 checksums before installing; Windows SmartScreen may warn when it is first run.' }
    exeProductVersion     = (Get-Item $exePath).VersionInfo.ProductVersion
    runtime               = 'win-x64, self-contained .NET ' + (dotnet --version)
    webView2Sdk           = $webView2Sdk
    webView2Runtime       = 'not bundled: uses the installed Microsoft Edge WebView2 Runtime (Evergreen)'
    testAutomationChannel = 'absent (checked by tools\verify-release.ps1)'
    sourceTreeSha256      = $sourceHash
    sourceFiles           = $sourceList.Count
    sourceCommit          = if ($ciBuild) { $ciBuild.commit } else { '' }
    builtBy               = if ($ciBuild) { $ciBuild.run } else { 'tools\build-release.ps1 on the developer PC' }
    files                 = @(Get-ChildItem $stage -File | Sort-Object Name | ForEach-Object {
        [ordered]@{ name = $_.Name; bytes = $_.Length; sha256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash }
    })
}
$manifestJson = $manifest | ConvertTo-Json -Depth 4
[IO.File]::WriteAllText((Join-Path $stage 'RELEASE-MANIFEST.json'), $manifestJson, (New-Object Text.UTF8Encoding($false)))

# Checksums of every file in the package; install.ps1 refuses to install if a file it installs does not match.
$sumLines = Get-ChildItem $stage -File | Sort-Object Name | ForEach-Object {
    '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash, $_.Name
}
[IO.File]::WriteAllLines((Join-Path $stage 'SHA256SUMS.txt'), [string[]]$sumLines)

$zip = Join-Path $dist "Armkro-$version-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip

$exe = Get-Item $exePath
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash
"{0}  {1}" -f $hash, (Split-Path $zip -Leaf) | Set-Content (Join-Path $dist "Armkro-$version-win-x64.zip.sha256") -Encoding ascii

# The manifest next to the zip also records the zip's own checksum (which cannot be inside the zip).
$outer = [ordered]@{ zip = (Split-Path $zip -Leaf); zipBytes = (Get-Item $zip).Length; zipSha256 = $hash; package = $manifest }
[IO.File]::WriteAllText((Join-Path $dist "Armkro-$version-win-x64.release.json"), ($outer | ConvertTo-Json -Depth 5), (New-Object Text.UTF8Encoding($false)))

# Description for automatic updates. Armkro trusts only its signature (tools\sign-update.ps1), not where it came from.
$updateManifest = Join-Path $dist 'armkro-win-x64.update.json'
$update = [ordered]@{
    product       = 'Armkro'
    platform      = 'win-x64'
    version       = $version
    buildId       = $buildId
    buildNumber   = [long]$buildNumber
    package       = (Split-Path $zip -Leaf)
    packageBytes  = (Get-Item $zip).Length
    packageSha256 = $hash
    exeBytes      = $exe.Length
    exeSha256     = (Get-FileHash $exePath -Algorithm SHA256).Hash
}
[IO.File]::WriteAllText($updateManifest, ($update | ConvertTo-Json), (New-Object Text.UTF8Encoding($false)))
Remove-Item "$updateManifest.sig" -Force -ErrorAction SilentlyContinue
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tools\sign-update.ps1') -Manifest $updateManifest
if ($LASTEXITCODE -ne 0) { Write-Host 'No update signature: this build can be installed by hand but not offered as an automatic update.' -ForegroundColor Yellow }

Write-Host ("Armkro.exe: {0:N1} MB, signature: {1}" -f ($exe.Length / 1MB), $signature.Status)
Write-Host ("Build ID:    {0}" -f $buildId)
Write-Host ("Package:     {0}" -f $zip)
Write-Host ("SHA-256:     {0}" -f $hash)
if ($signature.Status -ne 'Valid') { Write-Host 'UNSIGNED BUILD: say so wherever this package is published.' -ForegroundColor Yellow }
