<#
.SYNOPSIS
  Install the HotelDruid desk on this computer.

.DESCRIPTION
  Fetched on its own, this downloads HotelDruid-desktop.zip from the
  blazor-latest release and installs it. The release build writes the
  repository name into the value below.

  When the file already sits next to HotelDruid.Api.dll, that folder is installed
  and nothing is downloaded.

.EXAMPLE
  iex (irm https://github.com/owner/hotelDruid/releases/download/blazor-latest/install.ps1)

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1 -Repository owner/name
#>
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$repository = '__GITHUB_REPOSITORY__'
$packageUrl = ''
for ($i = 0; $i -lt $args.Count; $i++) {
    if ($args[$i] -eq '-Repository' -and ($i + 1) -lt $args.Count) { $repository = [string]$args[$i + 1] }
    if ($args[$i] -eq '-PackageUrl' -and ($i + 1) -lt $args.Count) { $packageUrl = [string]$args[$i + 1] }
}

function Test-PackageRoot([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path)) { return $false }
    return (Test-Path (Join-Path $Path 'HotelDruid.Api.dll')) -and (Test-Path (Join-Path $Path 'HotelDruid.ps1'))
}

function Invoke-HotelInstall([string]$ScriptPath) {
    $hostExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $proc = Start-Process -FilePath $hostExe -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$ScriptPath`" -Action Install" -Wait -PassThru
    if ($proc.ExitCode -ne 0) { throw "Install failed ($($proc.ExitCode))." }
}

$source = $PSScriptRoot
if (Test-PackageRoot $source) {
    Invoke-HotelInstall (Join-Path $source 'HotelDruid.ps1')
    return
}

if ([string]::IsNullOrWhiteSpace($packageUrl)) {
    if ($repository -notmatch '^[^/\s]+/[^/\s]+$') {
        throw "This installer does not know the GitHub repository yet. Download HotelDruid-desktop.zip, unzip it, and run HotelDruid.cmd."
    }
    $packageUrl = "https://github.com/$repository/releases/download/blazor-latest/HotelDruid-desktop.zip"
}

$stage = Join-Path $env:TEMP ('HotelDruid-stage-' + [guid]::NewGuid().ToString('n'))
$app = Join-Path $stage 'app'
New-Item -ItemType Directory -Path $app -Force | Out-Null
$zip = Join-Path $stage 'HotelDruid-desktop.zip'

$versionUrl = "https://github.com/$repository/releases/download/blazor-latest/version.json"
$expectedHash = ''
try {
    $versionFile = Invoke-RestMethod -Uri $versionUrl
    if ($versionFile.packages.desktop.sha256) { $expectedHash = [string]$versionFile.packages.desktop.sha256 }
    if ($versionFile.label) { Write-Host "Installing build $($versionFile.label)" -ForegroundColor Cyan }
}
catch {
    Write-Host "version.json was not read. The download continues without a recorded build." -ForegroundColor Yellow
}

Write-Host "Downloading $packageUrl" -ForegroundColor Cyan
Invoke-WebRequest -Uri $packageUrl -OutFile $zip
if ($expectedHash) {
    $actual = (Get-FileHash -Path $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $expectedHash.ToLowerInvariant()) {
        throw "The download hash does not match version.json."
    }
}
Expand-Archive -Path $zip -DestinationPath $app -Force
if (-not (Test-PackageRoot $app)) {
    throw 'The release package did not contain HotelDruid.Api.dll and HotelDruid.ps1.'
}

try {
    Invoke-HotelInstall (Join-Path $app 'HotelDruid.ps1')
}
finally {
    Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $stage
}
