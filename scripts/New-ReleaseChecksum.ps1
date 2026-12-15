[CmdletBinding()]
param(
    [string]$InstallerPath = 'installer\out-inno-1.5.3\Aetheris-Setup.exe',
    [string]$OutputPath = 'installer\out-inno-1.5.3\SHA256SUMS.txt'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$installer = if ([IO.Path]::IsPathRooted($InstallerPath)) { $InstallerPath } else { Join-Path $root $InstallerPath }
$output = if ([IO.Path]::IsPathRooted($OutputPath)) { $OutputPath } else { Join-Path $root $OutputPath }
if (-not (Test-Path $installer -PathType Leaf)) { throw "Release installer not found: $installer" }
$item = Get-Item $installer
if ($item.Length -lt 100000) { throw "Installer size is suspiciously small: $($item.Length) bytes" }
$hash = (Get-FileHash $installer -Algorithm SHA256).Hash.ToLowerInvariant()
$line = "$hash  Aetheris-Setup.exe"
[IO.File]::WriteAllText($output, $line + [Environment]::NewLine, [Text.Encoding]::ASCII)
$readBack = Get-Content $output -Raw
$parts = $readBack.Trim() -split '\s+'
if ($parts.Count -lt 2 -or $parts[0] -ne $hash -or -not $parts[1].EndsWith('Aetheris-Setup.exe', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Generated checksum manifest failed read-back validation.'
}
Write-Output "PASS checksum manifest: $output"
Write-Output "SHA256: $hash"
Write-Output 'Upload SHA256SUMS.txt as a separate asset in the same GitHub release as Aetheris-Setup.exe.'
