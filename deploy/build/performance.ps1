#!/usr/bin/env pwsh
<#
.SYNOPSIS
  Measure lookup and change on Hotel Belvedere, then on Demo Beachfront.

.DESCRIPTION
  Ordinary test.ps1 does not call this script. test.ps1 -Performance does.
  Belvedere runs alone. The resort is the publisher, the north desk, and one
  desk per building. The installed hotel is not stopped and its folder is not
  replaced. The numbers are written into Load-DemoHotel.md and Load-DemoResort.md.
#>
param(
    [switch]$ResumeResort
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$tool = Join-Path $repo 'tools\HotelDruid.Performance\HotelDruid.Performance.csproj'
$scenario = Join-Path $repo 'tools\HotelDruid.Scenario\HotelDruid.Scenario.csproj'
$apiProject = Join-Path $repo 'src\HotelDruid.Api\HotelDruid.Api.csproj'
$clientProject = Join-Path $repo 'src\HotelDruid.Client\HotelDruid.Client.csproj'
$apiOut = Join-Path $repo 'artifacts\perf\api'
$clientOut = Join-Path $repo 'artifacts\perf\client'
$reportDir = Join-Path $repo 'artifacts\performance'
$hotelMd = Join-Path $repo 'deploy\build\desktop\Load-DemoHotel.md'
$resortMd = Join-Path $repo 'deploy\build\desktop\Load-DemoResort.md'
$resortScript = Join-Path $repo 'deploy\build\desktop\Load-DemoResort.ps1'

$perfHome = Join-Path $env:ProgramData 'HotelDruid'
if (-not (Test-Path $perfHome)) {
    New-Item -ItemType Directory -Path $perfHome -Force | Out-Null
}
$belvedereRoot = Join-Path $perfHome 'perf-belvedere'
$resortRoot = Join-Path $perfHome 'perf-resort'
$belvedereUrl = 'http://127.0.0.1:5090'
$resortPort = 5180

function Test-PortFree([int]$Port) {
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $client.Connect('127.0.0.1', $Port)
        throw "Port $Port is already in use."
    }
    catch [System.Net.Sockets.SocketException] {
        return
    }
    finally {
        $client.Dispose()
    }
}

function Start-Desk([string]$Dll, [string]$DataRoot, [string]$Url, [string]$LogPath) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = (Get-Command dotnet).Source
    $psi.Arguments = "exec `"$Dll`""
    $psi.WorkingDirectory = Split-Path $Dll
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.EnvironmentVariables['HOTELDRUID_DATAROOT'] = $DataRoot
    $psi.EnvironmentVariables['ASPNETCORE_URLS'] = $Url
    $psi.EnvironmentVariables['ASPNETCORE_ENVIRONMENT'] = 'Development'
    $psi.EnvironmentVariables['Logging__LogLevel__Default'] = 'Warning'
    $psi.EnvironmentVariables['Logging__LogLevel__Microsoft.AspNetCore'] = 'Warning'
    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $psi
    $process.EnableRaisingEvents = $true
    Register-ObjectEvent -InputObject $process -EventName OutputDataReceived -MessageData $LogPath -Action {
        if ($EventArgs.Data) { Add-Content -Path $Event.MessageData -Value $EventArgs.Data }
    } | Out-Null
    Register-ObjectEvent -InputObject $process -EventName ErrorDataReceived -MessageData $LogPath -Action {
        if ($EventArgs.Data) { Add-Content -Path $Event.MessageData -Value $EventArgs.Data }
    } | Out-Null
    if (-not $process.Start()) { throw "The desk at $Url did not start." }
    $process.BeginOutputReadLine()
    $process.BeginErrorReadLine()
    return $process
}

function Wait-Desk([string]$Url) {
    $deadline = (Get-Date).AddMinutes(3)
    do {
        try {
            $status = Invoke-WebRequest -Uri ($Url.TrimEnd('/') + '/api/status') -UseBasicParsing -TimeoutSec 5
            if ($status.StatusCode -eq 200) { return }
        }
        catch { }
        Start-Sleep -Seconds 1
    } while ((Get-Date) -lt $deadline)
    throw "The desk at $Url did not answer."
}

$script:MeasureFailed = $false

function Invoke-Measure([string[]]$Arguments, [switch]$ContinueOnFailure) {
    & dotnet run --project $tool -c Release --no-build --no-launch-profile -- @Arguments
    if ($LASTEXITCODE -ne 0) {
        if ($ContinueOnFailure) {
            $script:MeasureFailed = $true
            Write-Host "The performance measure exited with code $LASTEXITCODE. The numbers gathered so far are still reported." -ForegroundColor Yellow
            return
        }
        throw "The performance measure exited with code $LASTEXITCODE."
    }
}

$started = @()
$jobs = @()
try {
    $free = (Get-PSDrive -Name ($pwd.Drive.Name)).Free
    if ($free -lt 15GB) { throw "This disk has less than 15 GB free. The full resort was not generated." }
    if (-not $ResumeResort) { Test-PortFree 5090 }
    Test-PortFree $resortPort
    foreach ($offset in 1..6) { Test-PortFree ($resortPort + $offset) }

    $dll = Join-Path $apiOut 'HotelDruid.Api.dll'
    $localJson = Join-Path $reportDir 'belvedere.json'
    $belvedereSeconds = 0
    $resortSeconds = 0
    if ($ResumeResort -and (Test-Path $dll) -and (Test-Path $localJson)) {
        Write-Host 'Using the hotel that was already published and the Belvedere measurement already on disk.' -ForegroundColor Cyan
        $saved = Get-Content (Join-Path $resortRoot 'demo-resort.json') -Raw | ConvertFrom-Json
        if ($saved.writeMilliseconds) { $resortSeconds = [int]($saved.writeMilliseconds / 1000) }
        $belvedereSeconds = 70
        New-Item -ItemType Directory -Path $reportDir -Force | Out-Null
        $logDir = Join-Path $reportDir 'logs'
        New-Item -ItemType Directory -Path $logDir -Force | Out-Null
        Write-Host 'Building the performance runner...' -ForegroundColor Cyan
        & dotnet build $tool -c Release --nologo
        if ($LASTEXITCODE -ne 0) { throw "The performance project build exited with code $LASTEXITCODE." }
    }
    else {
    Write-Host 'Publishing the desk with the screens embedded...' -ForegroundColor Cyan
    if (Test-Path $apiOut) { Remove-Item -Recurse -Force $apiOut }
    if (Test-Path $clientOut) { Remove-Item -Recurse -Force $clientOut }
    & dotnet publish $clientProject -c Release -o $clientOut --nologo
    if ($LASTEXITCODE -ne 0) { throw "The client publish exited with code $LASTEXITCODE." }
    & dotnet publish $apiProject -c Release -o $apiOut --nologo
    if ($LASTEXITCODE -ne 0) { throw "The API publish exited with code $LASTEXITCODE." }
    $python = Get-Command python -ErrorAction SilentlyContinue
    if (-not $python) { $python = Get-Command python3 -ErrorAction SilentlyContinue }
    if (-not $python) { throw 'Python is required to link the Blazor file names.' }
    & $python.Source (Join-Path $repo 'deploy\build\docker\link-assets.py') $clientOut
    if ($LASTEXITCODE -ne 0) { throw "Linking client assets exited with code $LASTEXITCODE." }
    $wwwroot = Join-Path $apiOut 'wwwroot'
    if (Test-Path $wwwroot) { Remove-Item -Recurse -Force $wwwroot }
    New-Item -ItemType Directory -Path $wwwroot | Out-Null
    Copy-Item -Path (Join-Path $clientOut 'wwwroot\*') -Destination $wwwroot -Recurse -Force
    if (-not (Test-Path (Join-Path $wwwroot 'index.html'))) { throw 'index.html was not embedded.' }
    if (-not (Test-Path (Join-Path $wwwroot '_framework\dotnet.js'))) { throw 'dotnet.js was not linked.' }

    Write-Host 'Building the performance runner...' -ForegroundColor Cyan
    & dotnet build $tool -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "The performance project build exited with code $LASTEXITCODE." }
    $playwright = Join-Path $repo 'tools\HotelDruid.Performance\bin\Release\net10.0\playwright.ps1'
    if (-not (Test-Path $playwright)) { throw "playwright.ps1 was not found at $playwright." }
    & powershell -NoProfile -ExecutionPolicy Bypass -File $playwright install chromium
    if ($LASTEXITCODE -ne 0) { throw "Playwright browser install exited with code $LASTEXITCODE." }

    New-Item -ItemType Directory -Path $reportDir -Force | Out-Null
    $logDir = Join-Path $reportDir 'logs'
    New-Item -ItemType Directory -Path $logDir -Force | Out-Null

    $today = (Get-Date).Date
    $start = $today.AddYears(-5).ToString('yyyy-MM-dd')
    $end = $today.AddMonths(6).ToString('yyyy-MM-dd')
    Write-Host "Writing Hotel Belvedere ($start through $end)..." -ForegroundColor Cyan
    $belvedereWatch = [System.Diagnostics.Stopwatch]::StartNew()
    & dotnet run --project $scenario -c Release --no-launch-profile -- --replace --data-root $belvedereRoot --start $start --end $end --rooms 20 --occupancy 0.67 --seed 20261114
    if ($LASTEXITCODE -ne 0) { throw "The Belvedere generator exited with code $LASTEXITCODE." }
    $belvedereWatch.Stop()

    Write-Host "Starting Belvedere at $belvedereUrl" -ForegroundColor Cyan
    $started += Start-Desk $dll $belvedereRoot $belvedereUrl (Join-Path $logDir 'belvedere.log')
    Wait-Desk $belvedereUrl
    Invoke-Measure @(
        'measure', '--out', $localJson,
        '--desk', "belvedere=$belvedereUrl",
        '--screen', 'belvedere',
        '--changes'
    )
    foreach ($process in $started) {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
    }
    $started = @()

    Write-Host 'Writing Demo Beachfront...' -ForegroundColor Cyan
    $resortWatch = [System.Diagnostics.Stopwatch]::StartNew()
    & powershell -NoProfile -ExecutionPolicy Bypass -File $resortScript -DataRoot $resortRoot -Port $resortPort -FilesOnly
    if ($LASTEXITCODE -ne 0) { throw "The resort generator exited with code $LASTEXITCODE." }
    $resortWatch.Stop()
    $belvedereSeconds = [int]$belvedereWatch.Elapsed.TotalSeconds
    $resortSeconds = [int]$resortWatch.Elapsed.TotalSeconds
    }
    $resortReportPath = Join-Path $resortRoot 'demo-resort.json'
    $resort = Get-Content -Path $resortReportPath -Raw | ConvertFrom-Json
    $publisher = $resort.desks | Where-Object { $_.role -eq 'publisher' } | Select-Object -First 1
    if (-not $publisher) { throw 'The resort report has no publisher.' }

    Write-Host "Starting the publisher at $($publisher.url)" -ForegroundColor Cyan
    $started += Start-Desk $dll $publisher.dataRoot $publisher.url (Join-Path $logDir 'publisher.log')
    Wait-Desk $publisher.url
    $publisherJson = Join-Path $reportDir 'publisher.json'
    Invoke-Measure @(
        'measure', '--out', $publisherJson,
        '--desk', "publisher=$($publisher.url)",
        '--screen', 'publisher'
    ) -ContinueOnFailure

    $subscriberArgs = @('measure', '--out', (Join-Path $reportDir 'subscribers.json'), '--desk', "publisher=$($publisher.url)", '--skip-lookup', 'publisher', '--catch-up', '--changes')
    foreach ($desk in $resort.desks) {
        if ($desk.role -eq 'publisher') { continue }
        Write-Host "Starting $($desk.nodeId) at $($desk.url)" -ForegroundColor Cyan
        $started += Start-Desk $dll $desk.dataRoot $desk.url (Join-Path $logDir "$($desk.nodeId).log")
        $subscriberArgs += @('--desk', "$($desk.nodeId)=$($desk.url)")
    }
    foreach ($desk in $resort.desks) {
        if ($desk.role -eq 'publisher') { continue }
        Wait-Desk $desk.url
    }
    $subscriberArgs += @('--screen', 'north', '--screen', 'dune', '--catch-up-hours', '72')
    Invoke-Measure $subscriberArgs -ContinueOnFailure

    & dotnet run --project $tool -c Release --no-build --no-launch-profile -- report `
        --hotel $hotelMd `
        --resort-md $resortMd `
        --local $localJson `
        --resort $publisherJson `
        --resort (Join-Path $reportDir 'subscribers.json') `
        --generated-belvedere $belvedereSeconds `
        --generated-resort $resortSeconds
    if ($LASTEXITCODE -ne 0) { throw "The performance report exited with code $LASTEXITCODE." }
    Write-Host 'Performance numbers are in the two demo documents.' -ForegroundColor Green
    if ($script:MeasureFailed) { throw 'A performance check did not pass. The documents still contain the times that were recorded.' }
}
finally {
    foreach ($process in $started) {
        if ($process -and -not $process.HasExited) {
            Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        }
    }
    Get-EventSubscriber | Where-Object { $_.SourceObject -is [System.Diagnostics.Process] } | Unregister-Event -ErrorAction SilentlyContinue
}
