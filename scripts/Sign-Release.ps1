<#
.SYNOPSIS
  Signs and verifies the Aetheris release binaries with Authenticode.
.DESCRIPTION
  Uses SHA-256 and an RFC 3161 timestamp over HTTPS.
  Missing signing credentials are an error, never a successful no-op.
#>
[CmdletBinding()]
param(
    [string[]]$FilePath = @('dist\Aetheris.exe', 'dist\dlrow-core.dll'),
    [string]$CertThumbprint = '',
    [string]$PfxPath = '',
    [string]$TimestampUrl = 'https://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot

$signtool = $null
$sdkRoot = 'C:\Program Files (x86)\Windows Kits\10\bin'
if (Test-Path $sdkRoot) {
    $candidates = Get-ChildItem $sdkRoot -Directory -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending |
        ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' }
    foreach ($candidate in $candidates) {
        if (Test-Path $candidate -PathType Leaf) { $signtool = $candidate; break }
    }
}
if (-not $signtool) {
    throw 'SignTool not found. Install the Windows SDK signing tools.'
}
if ($TimestampUrl -notmatch '^https://') {
    throw 'The timestamp server must use HTTPS.'
}

$resolvedFiles = @(
    foreach ($item in $FilePath) {
        $candidate = if ([IO.Path]::IsPathRooted($item)) { $item } else { Join-Path $root $item }
        if (-not (Test-Path $candidate -PathType Leaf)) {
            throw "Signing target not found: $candidate"
        }
        (Resolve-Path $candidate).Path
    }
)
if ($resolvedFiles.Count -eq 0) { throw 'No files were supplied for signing.' }

$signArgs = @('sign', '/fd', 'SHA256', '/tr', $TimestampUrl, '/td', 'SHA256', '/v')
$plainPassword = $null
$securePassword = $null
$ptr = [IntPtr]::Zero

if (-not [string]::IsNullOrWhiteSpace($CertThumbprint)) {
    $signArgs += @('/sha1', ($CertThumbprint -replace '\s', ''), '/sm')
}
elseif (-not [string]::IsNullOrWhiteSpace($PfxPath)) {
    $pfxResolved = if ([IO.Path]::IsPathRooted($PfxPath)) { $PfxPath } else { Join-Path $root $PfxPath }
    if (-not (Test-Path $pfxResolved -PathType Leaf)) { throw "PFX certificate not found: $pfxResolved" }
    $signArgs += @('/f', (Resolve-Path $pfxResolved).Path)
    $securePassword = Read-Host 'PFX password (empty if none)' -AsSecureString
    $ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($securePassword)
    $plainPassword = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr)
    if (-not [string]::IsNullOrEmpty($plainPassword)) { $signArgs += @('/p', $plainPassword) }
}
else {
    throw 'Signing blocked: provide -CertThumbprint or -PfxPath. No file was changed.'
}

try {
    foreach ($file in $resolvedFiles) {
        & $signtool @signArgs $file
        if ($LASTEXITCODE -ne 0) { throw "SignTool failed for '$file' (exit code $LASTEXITCODE)." }
    }
}
finally {
    if ($ptr -ne [IntPtr]::Zero) { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr) }
    if ($null -ne $securePassword) { $securePassword.Dispose() }
    $plainPassword = $null
}

foreach ($file in $resolvedFiles) {
    & $signtool verify /pa /all /v $file
    if ($LASTEXITCODE -ne 0) { throw "Authenticode verification failed for '$file' (exit code $LASTEXITCODE)." }
    $signature = Get-AuthenticodeSignature -FilePath $file
    if ($signature.Status -ne 'Valid') {
        throw "Signature for '$file' is not valid: $($signature.Status)."
    }
    Write-Host "SIGNATURE VALID: $file - $($signature.SignerCertificate.Subject)"
}
