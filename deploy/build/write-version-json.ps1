<#
.SYNOPSIS
  Write version.json for the blazor-latest release.

.DESCRIPTION
  Records the version, CI build number, commit, package files with SHA-256,
  and the container image digest. CI uploads this file after the packages.
#>
param(
    [Parameter(Mandatory = $true)][string]$OutFile,
    [int]$Build = 0,
    [string]$Commit = '',
    [string]$DesktopZip = '',
    [string]$WinZip = '',
    [string]$LinuxZip = '',
    [string]$Image = '',
    [string]$Digest = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Resolve-Path (Join-Path $PSScriptRoot '../..')
[xml]$props = Get-Content -Path (Join-Path $root 'Directory.Build.props')
$version = [string]$props.Project.PropertyGroup.Version
if ($Build -le 0) {
    $fromEnv = [string]$env:HOTELDRUID_BUILD_NUMBER
    if ($fromEnv -match '^\d+$') { $Build = [int]$fromEnv }
}
if ($Build -le 0) { $Build = 0 }
if ([string]::IsNullOrWhiteSpace($Commit)) { $Commit = [string]$env:GITHUB_SHA }
if ([string]::IsNullOrWhiteSpace($Commit)) { $Commit = 'local' }

function Get-Sha256([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path $Path)) { return '' }
    return (Get-FileHash -Path $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

$packages = [ordered]@{}
if ($DesktopZip -and (Test-Path $DesktopZip)) {
    $packages.desktop = [ordered]@{ file = [IO.Path]::GetFileName($DesktopZip); sha256 = Get-Sha256 $DesktopZip }
}
if ($WinZip -and (Test-Path $WinZip)) {
    $packages.'win-x64' = [ordered]@{ file = [IO.Path]::GetFileName($WinZip); sha256 = Get-Sha256 $WinZip }
}
if ($LinuxZip -and (Test-Path $LinuxZip)) {
    $packages.'linux-x64' = [ordered]@{ file = [IO.Path]::GetFileName($LinuxZip); sha256 = Get-Sha256 $LinuxZip }
}

$document = [ordered]@{
    version = $version
    build = $Build
    label = "$version.$Build"
    commit = $Commit
    publishedUtc = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')
    packages = $packages
    container = [ordered]@{
        image = $Image
        digest = $Digest
    }
}

$json = $document | ConvertTo-Json -Depth 6
[System.IO.File]::WriteAllText($OutFile, $json)
Write-Host "Wrote $OutFile"
