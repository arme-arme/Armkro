<#
.SYNOPSIS
    Signs an Armchro update description, or (once) creates the key that signs them.
.DESCRIPTION
    Armchro only installs an update whose description (armchro-win-x64.update.json: build number, sizes and SHA-256
    of the package and of Armchro.exe) is signed with this key. Its public half is in
    src\Armchro.Core\Updates\UpdateManifest.cs (UpdateKeys).
    The private half is a Windows key of the current user (ECDSA P-256) that is created as not exportable: neither
    this script nor anyone copying files can read it, and it never leaves this PC. If it is lost (new PC, reinstalled
    Windows), create a new one, put its public half into UpdateKeys and install that build once by hand.
    This is not the Android signing key, and not a code-signing certificate: Windows still shows Armchro.exe as unsigned.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\sign-update.ps1 -CreateKey
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\sign-update.ps1 -Manifest dist\armchro-win-x64.update.json
#>
[CmdletBinding()]
param(
    [switch]$CreateKey,
    [string]$Manifest,
    # Another key name is only used by the end-to-end tests.
    [string]$KeyName = 'Armchro Windows update signing'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Core
$provider = [Security.Cryptography.CngProvider]::MicrosoftSoftwareKeyStorageProvider

if ($CreateKey -and -not [Security.Cryptography.CngKey]::Exists($KeyName, $provider)) {
    $options = New-Object Security.Cryptography.CngKeyCreationParameters
    $options.Provider = $provider
    $options.ExportPolicy = [Security.Cryptography.CngExportPolicies]::None
    $options.KeyUsage = [Security.Cryptography.CngKeyUsages]::Signing
    [Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::ECDsaP256, $KeyName, $options).Dispose()
    Write-Host "Created the signing key '$KeyName' (not exportable, current user only)."
}

if (-not [Security.Cryptography.CngKey]::Exists($KeyName, $provider)) {
    Write-Host "The signing key '$KeyName' does not exist on this PC. Create it once with -CreateKey." -ForegroundColor Red
    exit 1
}

$key = [Security.Cryptography.CngKey]::Open($KeyName, $provider)
try {
    if ($CreateKey) {
        # Public half only: an 8-byte header, then X and Y.
        $blob = $key.Export([Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)
        Write-Host ('Public key for UpdateKeys: ' + [Convert]::ToBase64String($blob, 8, 64))
    }

    if ($Manifest) {
        $ecdsa = New-Object Security.Cryptography.ECDsaCng $key
        $ecdsa.HashAlgorithm = [Security.Cryptography.CngAlgorithm]::Sha256
        $bytes = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Manifest))
        $signature = $ecdsa.SignData($bytes)
        if (-not $ecdsa.VerifyData($bytes, $signature)) { throw 'The new signature does not verify.' }
        [IO.File]::WriteAllText((Resolve-Path -LiteralPath $Manifest).Path + '.sig', [Convert]::ToBase64String($signature))
        Write-Host "Signed $Manifest"
    }
} finally {
    $key.Dispose()
}
exit 0
