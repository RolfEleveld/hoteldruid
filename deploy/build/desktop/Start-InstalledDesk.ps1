<#
.SYNOPSIS
  Keep the desk running on the build the Manager recorded as installed.

.DESCRIPTION
  The Local Service startup task runs this script. It reads manager.json,
  starts versions\<installed label>, and starts that build again if the
  process stops. A reboot therefore starts the switched build, not the
  original app folder.
#>
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$MachineRoot = Join-Path $env:ProgramData 'HotelDruid'
$MetaPath = Join-Path $MachineRoot 'install-meta.json'
$ManagerPath = Join-Path $MachineRoot 'manager\manager.json'
$LogDir = Join-Path $MachineRoot 'logs'

function Read-Json([string]$Path) {
    if (-not (Test-Path $Path)) { return $null }
    return Get-Content -Path $Path -Raw | ConvertFrom-Json
}

function Get-InstalledHouse {
    $document = Read-Json $ManagerPath
    if (-not $document -or -not $document.houses) { return $null }
    $houses = @($document.houses)
    $desk = $houses | Where-Object { $_.name -eq 'desk' } | Select-Object -First 1
    if ($desk) { return $desk }
    return $houses | Select-Object -First 1
}

function Test-Health([string]$Url) {
    try {
        $response = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 2
        return [int]$response.StatusCode -eq 200
    }
    catch {
        return $false
    }
}

$meta = Read-Json $MetaPath
$dotnet = 'dotnet'
if ($meta -and $meta.appDir) {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { $dotnet = $cmd.Source }
}

while ($true) {
    $house = Get-InstalledHouse
    $label = $null
    $dataDir = Join-Path $MachineRoot 'data'
    $httpPort = 5000
    $httpsPort = 5001
    $thumb = ''
    if ($house) {
        $label = [string]$house.installedLabel
        if ($house.dataFolder) { $dataDir = [string]$house.dataFolder }
        if ($house.httpPort) { $httpPort = [int]$house.httpPort }
        if ($house.httpsPort) { $httpsPort = [int]$house.httpsPort }
    }
    if ($meta) {
        if (-not $label -and $meta.version) { $label = [string]$meta.version }
        if ($meta.thumbprint) { $thumb = [string]$meta.thumbprint }
        if ($meta.dataDir -and -not $house) { $dataDir = [string]$meta.dataDir }
        if ($meta.httpPort -and -not $house) { $httpPort = [int]$meta.httpPort }
        if ($meta.httpsPort -and -not $house) { $httpsPort = [int]$meta.httpsPort }
    }

    $health = "https://127.0.0.1:$httpsPort/health"
    if (Test-Health $health) {
        Start-Sleep -Seconds 2
        continue
    }

    $versionDir = $null
    if ($label) {
        $candidate = Join-Path $MachineRoot "versions\$label"
        if (Test-Path (Join-Path $candidate 'HotelDruid.Api.dll')) { $versionDir = $candidate }
    }
    if (-not $versionDir) { $versionDir = Join-Path $MachineRoot 'app' }

    $env:HOTELDRUID_DATAROOT = $dataDir
    $env:HOTELDRUID_LOGDIR = $LogDir
    $env:HOTELDRUID_MANAGER_ROOT = $MachineRoot
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    if ($thumb) {
        $env:ASPNETCORE_Kestrel__Certificates__Default__Thumbprint = $thumb
        $env:ASPNETCORE_Kestrel__Certificates__Default__Store = 'My'
        $env:ASPNETCORE_Kestrel__Certificates__Default__Location = 'LocalMachine'
    }

    if (-not (Test-Path $LogDir)) { New-Item -ItemType Directory -Path $LogDir | Out-Null }
    $dll = Join-Path $versionDir 'HotelDruid.Api.dll'
    $exe = Join-Path $versionDir 'HotelDruid.Api.exe'
    $urls = "http://localhost:$httpPort;https://localhost:$httpsPort"
    if (Test-Path $exe) {
        $process = Start-Process -FilePath $exe -ArgumentList "--urls `"$urls`"" -WorkingDirectory $versionDir -PassThru -WindowStyle Hidden
    }
    else {
        $process = Start-Process -FilePath $dotnet -ArgumentList "`"$dll`" --urls `"$urls`"" -WorkingDirectory $versionDir -PassThru -WindowStyle Hidden
    }
    Wait-Process -Id $process.Id
}
