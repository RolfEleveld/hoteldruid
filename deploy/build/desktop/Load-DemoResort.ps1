<#
.SYNOPSIS
  Build Demo Beachfront and the hotel-link desks from the replication test.

.DESCRIPTION
  Writes a publisher with five buildings of 100 rooms, about ten years at 78%
  occupancy, and guests who return once a year on roughly the same dates.
  North keeps every building. Each building has its own desk, the way the east
  wing in the hotel-link test keeps only East. See Load-DemoResort.md.

  The live HotelDruid service is not stopped and its data folder is not replaced.
  After the files are written, the publisher, the north desk, and one desk per
  building are started. Pass -FilesOnly to write the folders and leave them stopped.
#>
param(
    [string]$DataRoot = $(Join-Path $env:ProgramData 'HotelDruid\demo-resort'),
    [int]$Buildings = 5,
    [int]$RoomsPerBuilding = 100,
    [double]$Occupancy = 0.78,
    [double]$Returning = 0.20,
    [int]$Years = 10,
    [int]$AheadMonths = 6,
    [int]$Seed = 20261213,
    [int]$Port = 5080,
    [switch]$SkipFeed,
    [switch]$FilesOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$scenario = Join-Path $repo 'tools\HotelDruid.Scenario\HotelDruid.Scenario.csproj'
$apiProject = Join-Path $repo 'src\HotelDruid.Api\HotelDruid.Api.csproj'
if (-not (Test-Path $scenario)) { throw "HotelDruid.Scenario was not found at $scenario." }

$occupancyText = $Occupancy.ToString([System.Globalization.CultureInfo]::InvariantCulture)
$returningText = $Returning.ToString([System.Globalization.CultureInfo]::InvariantCulture)
$arguments = @(
    'run', '--project', $scenario, '-c', 'Release', '--no-launch-profile', '--',
    '--resort', '--replace',
    '--data-root', $DataRoot,
    '--buildings', $Buildings,
    '--rooms-per-building', $RoomsPerBuilding,
    '--occupancy', $occupancyText,
    '--returning', $returningText,
    '--years', $Years,
    '--ahead-months', $AheadMonths,
    '--seed', $Seed,
    '--port', $Port
)
if ($SkipFeed) { $arguments += '--skip-feed' }

Write-Host "Demo Beachfront: $Buildings buildings, $RoomsPerBuilding rooms, occupancy $occupancyText, returning $returningText" -ForegroundColor Cyan
Write-Host "Folder: $DataRoot" -ForegroundColor Cyan
& dotnet @arguments
if ($LASTEXITCODE -ne 0) { throw "The resort generator exited with code $LASTEXITCODE." }

$reportPath = Join-Path $DataRoot 'demo-resort.json'
if (-not (Test-Path $reportPath)) { throw "The generator did not write $reportPath." }
$report = Get-Content -Path $reportPath -Raw | ConvertFrom-Json
Write-Host ("History occupancy {0:P1}. Returning stays {1}. Feed {2}." -f $report.historyOccupancy, $report.returningStays, $report.feedHead) -ForegroundColor Green
Write-Host "Shared secret: $($report.secret)" -ForegroundColor Green
foreach ($desk in $report.desks) {
    $houses = if ($desk.houses) { $desk.houses -join ', ' } else { 'every building' }
    Write-Host ("{0,-12} {1,-12} {2}  {3}" -f $desk.role, $desk.nodeId, $desk.url, $houses)
}

if ($FilesOnly) {
    Write-Host 'The desks were written and left stopped.' -ForegroundColor Cyan
    return
}

Write-Host 'Building the hotel API...' -ForegroundColor Cyan
& dotnet build $apiProject -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw "The API build exited with code $LASTEXITCODE." }
$dll = Join-Path $repo 'src\HotelDruid.Api\bin\Release\net10.0\HotelDruid.Api.dll'
if (-not (Test-Path $dll)) { throw "HotelDruid.Api.dll was not found at $dll." }

$pidFile = Join-Path $DataRoot 'demo-resort.pids'
$pids = @()
foreach ($desk in $report.desks) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = (Get-Command dotnet).Source
    $psi.Arguments = "exec `"$dll`""
    $psi.WorkingDirectory = Split-Path $dll
    $psi.UseShellExecute = $false
    $psi.EnvironmentVariables['HOTELDRUID_DATAROOT'] = $desk.dataRoot
    $psi.EnvironmentVariables['ASPNETCORE_URLS'] = $desk.url
    $psi.EnvironmentVariables['ASPNETCORE_ENVIRONMENT'] = 'Development'
    $psi.EnvironmentVariables['HOTELDRUID_CACHE'] = 'false'
    $process = [System.Diagnostics.Process]::Start($psi)
    if (-not $process) { throw "The $($desk.nodeId) desk did not start." }
    $pids += $process.Id
    Write-Host "Started $($desk.nodeId) ($($process.Id)) at $($desk.url)" -ForegroundColor Cyan
}
$pids | Set-Content -Path $pidFile -Encoding ascii

$deadline = (Get-Date).AddSeconds(60)
$publisher = $report.desks | Where-Object { $_.role -eq 'publisher' } | Select-Object -First 1
do {
    try {
        $status = Invoke-WebRequest -Uri ($publisher.url.TrimEnd('/') + '/api/status') -UseBasicParsing -TimeoutSec 2
        if ($status.StatusCode -eq 200) { break }
    }
    catch { }
    Start-Sleep -Seconds 1
} while ((Get-Date) -lt $deadline)

Write-Host "Desks are starting. Stop them with: Get-Content '$pidFile' | ForEach-Object { Stop-Process -Id `$_ }" -ForegroundColor Green
