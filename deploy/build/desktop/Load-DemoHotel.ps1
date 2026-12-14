<#
.SYNOPSIS
  Save the current desk, then load a Belvedere demo that crosses today.

.DESCRIPTION
  Calculates the range from this computer's clock: five years of history and six
  months of reservations ahead. Writes an export of the current hotel into the
  current user's Temp folder, then replaces C:\ProgramData\HotelDruid\data.
  The export path is printed at the end. The live hotel on another computer is
  not used. Run this in an administrator PowerShell on the desk that should
  receive the demo.

  -Document, after the demo is answering, takes pictures of the desk, the
  reservations, the rooms, the calendar, and the ledger. The pictures go to
  docs/readme, and the root README shows them. The checkout is the folder
  above this script, or the current directory when this file is the installed
  copy. Start the command in that checkout.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File .\Load-DemoHotel.ps1 -Document
#>
param(
    [string]$DataRoot = $(Join-Path $env:ProgramData 'HotelDruid\data'),
    [int]$Rooms = 20,
    [double]$Occupancy = 0.67,
    [int]$Seed = 20261114,
    [string]$BaseUrl = 'https://localhost:5001/',
    [switch]$Document,
    [string]$Checkout = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$TaskName = 'HotelDruid'

function Test-IsAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-CheckoutRoot([string]$Start) {
    if ([string]::IsNullOrWhiteSpace($Start)) { return $null }
    if (-not (Test-Path -LiteralPath $Start)) { return $null }
    $dir = (Resolve-Path -LiteralPath $Start).Path
    while ($dir) {
        $tool = Join-Path $dir 'tools\HotelDruid.Shots\HotelDruid.Shots.csproj'
        $readme = Join-Path $dir 'README.md'
        if ((Test-Path -LiteralPath $tool) -and (Test-Path -LiteralPath $readme)) { return $dir }
        $parent = Split-Path -Path $dir -Parent
        if (-not $parent -or $parent -eq $dir) { return $null }
        $dir = $parent
    }
    return $null
}

function Resolve-CheckoutRoot {
    if ($Checkout) {
        $given = Get-CheckoutRoot $Checkout
        if ($given) { return $given }
        throw "The checkout was not found at $Checkout."
    }
    $fromScript = Get-CheckoutRoot $PSScriptRoot
    if ($fromScript) { return $fromScript }
    return Get-CheckoutRoot (Get-Location).Path
}

function Invoke-ReadmePictures {
    param(
        [string]$Url,
        [string]$Root,
        [string]$Dotnet
    )
    $project = Join-Path $Root 'tools\HotelDruid.Shots\HotelDruid.Shots.csproj'
    $outDir = Join-Path $Root 'docs\readme'
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
    $hasPreference = Test-Path variable:PSNativeCommandUseErrorActionPreference
    $preference = $false
    if ($hasPreference) {
        $preference = $PSNativeCommandUseErrorActionPreference
        $PSNativeCommandUseErrorActionPreference = $false
    }
    try {
        Write-Host 'Building the picture tool...' -ForegroundColor Cyan
        & $Dotnet build $project -c Release --nologo
        if ($LASTEXITCODE -ne 0) { throw "The picture tool build exited with code $LASTEXITCODE." }
        $playwright = Join-Path $Root 'tools\HotelDruid.Shots\bin\Release\net10.0\playwright.ps1'
        if (-not (Test-Path -LiteralPath $playwright)) { throw "playwright.ps1 was not found at $playwright." }
        Write-Host 'Checking the browser for the pictures...' -ForegroundColor Cyan
        & powershell -NoProfile -ExecutionPolicy Bypass -File $playwright install chromium
        if ($LASTEXITCODE -ne 0) { throw "The browser install exited with code $LASTEXITCODE." }
        $dll = Join-Path $Root 'tools\HotelDruid.Shots\bin\Release\net10.0\HotelDruid.Shots.dll'
        Write-Host 'Taking the desk pictures...' -ForegroundColor Cyan
        & $Dotnet $dll --base-url $Url --out $outDir
        if ($LASTEXITCODE -ne 0) { throw "The picture tool exited with code $LASTEXITCODE." }
    }
    finally {
        if ($hasPreference) { $PSNativeCommandUseErrorActionPreference = $preference }
    }
    Write-Host "Pictures: $outDir" -ForegroundColor Green
}

if ($Document) {
    $foundCheckout = Resolve-CheckoutRoot
    if (-not $foundCheckout) {
        throw 'The pictures need the HotelDruid checkout. Start this command in that folder, or run deploy\build\desktop\Load-DemoHotel.ps1 there.'
    }
    $Checkout = $foundCheckout
}

if (-not (Test-IsAdministrator)) {
    Write-Host 'Administrator approval is required.' -ForegroundColor Yellow
    $launch = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    if ($PSBoundParameters.ContainsKey('DataRoot')) { $launch += " -DataRoot `"$DataRoot`"" }
    if ($PSBoundParameters.ContainsKey('Rooms')) { $launch += " -Rooms $Rooms" }
    if ($PSBoundParameters.ContainsKey('Occupancy')) {
        $occupancyArgument = $Occupancy.ToString([System.Globalization.CultureInfo]::CurrentCulture)
        $launch += " -Occupancy $occupancyArgument"
    }
    if ($PSBoundParameters.ContainsKey('Seed')) { $launch += " -Seed $Seed" }
    if ($PSBoundParameters.ContainsKey('BaseUrl')) { $launch += " -BaseUrl `"$BaseUrl`"" }
    if ($Document) { $launch += ' -Document' }
    if ($Checkout) { $launch += " -Checkout `"$Checkout`"" }
    $elevated = Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -ArgumentList $launch -Verb RunAs -Wait -PassThru
    if ($elevated) { exit $elevated.ExitCode }
    exit 1
}

function Get-HealthCode([string]$Url) {
    $hasPreference = Test-Path variable:PSNativeCommandUseErrorActionPreference
    $preference = $false
    if ($hasPreference) {
        $preference = $PSNativeCommandUseErrorActionPreference
        $PSNativeCommandUseErrorActionPreference = $false
    }
    try {
        $code = & curl.exe -k -s -o NUL -w '%{http_code}' --max-time 5 $Url
        if (-not $code) { return '000' }
        return ([string]$code).Trim()
    }
    catch {
        return '000'
    }
    finally {
        if ($hasPreference) { $PSNativeCommandUseErrorActionPreference = $preference }
    }
}

function Invoke-Curl {
    param([string[]]$ArgumentList)
    $hasPreference = Test-Path variable:PSNativeCommandUseErrorActionPreference
    $preference = $false
    if ($hasPreference) {
        $preference = $PSNativeCommandUseErrorActionPreference
        $PSNativeCommandUseErrorActionPreference = $false
    }
    try {
        return (& curl.exe @ArgumentList)
    }
    finally {
        if ($hasPreference) { $PSNativeCommandUseErrorActionPreference = $preference }
    }
}

function Test-ZipFile([string]$Path) {
    if (-not (Test-Path $Path)) { return $false }
    $stream = [System.IO.File]::OpenRead($Path)
    try {
        if ($stream.Length -lt 4) { return $false }
        $first = $stream.ReadByte()
        $second = $stream.ReadByte()
        return ($first -eq 0x50 -and $second -eq 0x4B)
    }
    finally {
        $stream.Close()
    }
}

$today = (Get-Date).Date
$start = $today.AddYears(-5).ToString('yyyy-MM-dd')
$end = $today.AddMonths(6).ToString('yyyy-MM-dd')
$scenario = Join-Path $PSScriptRoot 'scenario\HotelDruid.Scenario.dll'
if (-not (Test-Path -LiteralPath $scenario)) {
    $installedScenario = Join-Path $env:ProgramData 'HotelDruid\app\scenario\HotelDruid.Scenario.dll'
    if (Test-Path -LiteralPath $installedScenario) { $scenario = $installedScenario }
}
$dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { throw "dotnet.exe was not found at $dotnet." }
if (-not (Test-Path -LiteralPath $scenario)) { throw "HotelDruid.Scenario.dll was not found next to this script or in $(Join-Path $env:ProgramData 'HotelDruid\app\scenario')." }

Write-Host "Demo range: $start through $end ($Rooms rooms, occupancy $Occupancy, seed $Seed)" -ForegroundColor Cyan

$healthUrl = $BaseUrl.TrimEnd('/') + '/health'
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$dest = Join-Path $env:TEMP "HotelDruid-demo-backup-$stamp"
New-Item -ItemType Directory -Path $dest -Force | Out-Null
$exportFile = Join-Path $dest 'hoteldruid-export.zip'
$health = Get-HealthCode $healthUrl
if ($health -ne '200') {
    throw "The desk did not answer at $healthUrl (HTTP $health). The current hotel was left in place."
}

Write-Host 'Writing the data export...' -ForegroundColor Cyan
$savedPath = ''
$fallback = ''
$exportError = ''
$createBody = Join-Path $dest 'create.json'
$code = Invoke-Curl -ArgumentList @('-k', '-s', '-S', '-m', '300', '-o', $createBody, '-w', '%{http_code}', '-X', 'POST', '-H', 'Content-Type: application/json', '-d', '{}', ($BaseUrl.TrimEnd('/') + '/api/export/create'))
if (([string]$code).Trim() -eq '200' -and (Test-Path $createBody)) {
    $created = Get-Content -Path $createBody -Raw | ConvertFrom-Json
    $exportId = [string]$created.ExportId
    $status = [string]$created.Status
    $deadline = (Get-Date).AddMinutes(5)
    while ($status -ne 'completed' -and $status -ne 'failed' -and (Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 2
        $statusBody = Join-Path $dest 'status.json'
        Invoke-Curl -ArgumentList @('-k', '-s', '-S', '-m', '30', '-o', $statusBody, ($BaseUrl.TrimEnd('/') + "/api/export/$exportId/status")) | Out-Null
        $statusJson = Get-Content -Path $statusBody -Raw | ConvertFrom-Json
        $status = [string]$statusJson.Status
    }
    if ($status -eq 'completed') {
        Invoke-Curl -ArgumentList @('-k', '-s', '-S', '-m', '300', '-o', $exportFile, ($BaseUrl.TrimEnd('/') + "/api/export/$exportId/download")) | Out-Null
        if (Test-ZipFile $exportFile) { $savedPath = $exportFile }
        else { $exportError = 'The export download was not a zip file.' }
    }
    else {
        $exportError = "Export status was '$status'."
    }
}
else {
    $exportError = "Export request returned HTTP $code."
}

if (-not $savedPath) {
    $log = Join-Path $env:ProgramData 'HotelDruid\logs\api.log'
    if (Test-Path $log) {
        $reason = @(Get-Content -Path $log -Tail 60 | Where-Object { $_ -match 'Exception|denied|Export .+ failed' } | Select-Object -Last 1)
        if ($reason.Count -eq 1) { $exportError = ($exportError + ' ' + $reason[0].Trim()).Trim() }
    }
    Write-Host "The export API did not produce a zip. $exportError" -ForegroundColor Yellow
    if (-not (Test-Path $DataRoot)) {
        throw "There is no hotel folder to copy. The current hotel was left in place."
    }
    Write-Host 'Copying the hotel folder instead...' -ForegroundColor Yellow
    $fallback = Join-Path $dest 'data'
    New-Item -ItemType Directory -Path $fallback -Force | Out-Null
    Copy-Item -Path (Join-Path $DataRoot '*') -Destination $fallback -Recurse -Force
    $copied = @(Get-ChildItem -Path $fallback -Recurse -File -ErrorAction SilentlyContinue).Count
    $sourceCount = @(Get-ChildItem -Path $DataRoot -Recurse -File -ErrorAction SilentlyContinue).Count
    if ($sourceCount -gt 0 -and $copied -eq 0) {
        throw "The hotel folder copy is empty. The current hotel was left in place."
    }
    $savedPath = $fallback
}

$note = [ordered]@{
    exportedAt = (Get-Date).ToString('o')
    user = [Environment]::UserName
    machine = [Environment]::MachineName
    dataDir = $DataRoot
    exportFile = $(if ($savedPath -like '*.zip') { $savedPath } else { '' })
    fallbackCopy = $fallback
    exportError = $exportError
    start = $start
    end = $end
    rooms = $Rooms
    occupancy = $Occupancy
    seed = $Seed
}
$note | ConvertTo-Json | Set-Content -Path (Join-Path $dest 'demo-backup.json') -Encoding UTF8
Write-Host "Export: $savedPath" -ForegroundColor Green

Write-Host 'Stopping the HotelDruid service...' -ForegroundColor Yellow
Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
$stopped = (Get-Date).AddSeconds(20)
do {
    $state = (Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue).State
    if ($state -ne 'Running') { break }
    Start-Sleep -Seconds 1
} while ((Get-Date) -lt $stopped)

$appDir = Join-Path $env:ProgramData 'HotelDruid\app'
$parents = @(Get-CimInstance Win32_Process -Filter "Name = 'cmd.exe'" | Where-Object { [string]$_.CommandLine -like "*$appDir*" })
foreach ($parent in $parents) {
    Get-CimInstance Win32_Process | Where-Object { $_.ParentProcessId -eq $parent.ProcessId -and [string]$_.CommandLine -match 'HotelDruid\.Api\.dll' } | ForEach-Object {
        Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue
    }
    Stop-Process -Id $parent.ProcessId -Force -ErrorAction SilentlyContinue
}
Start-Sleep -Seconds 2

$replaced = $false
try {
    if ((Get-HealthCode $healthUrl) -eq '200') {
        throw 'The desk is still answering, so the data was not replaced.'
    }
    Write-Host "Replacing $DataRoot" -ForegroundColor Cyan
    $occupancyText = $Occupancy.ToString([System.Globalization.CultureInfo]::InvariantCulture)
    $hasPreference = Test-Path variable:PSNativeCommandUseErrorActionPreference
    $preference = $false
    if ($hasPreference) {
        $preference = $PSNativeCommandUseErrorActionPreference
        $PSNativeCommandUseErrorActionPreference = $false
    }
    try {
        & $dotnet $scenario --data-root $DataRoot --replace --start $start --end $end --rooms $Rooms --occupancy $occupancyText --seed $Seed
        if ($LASTEXITCODE -ne 0) { throw "The demo generator exited with code $LASTEXITCODE." }
    }
    finally {
        if ($hasPreference) { $PSNativeCommandUseErrorActionPreference = $preference }
    }
    $replaced = $true
}
finally {
    Write-Host 'Starting the HotelDruid service...' -ForegroundColor Cyan
    Start-ScheduledTask -TaskName $TaskName
}

$ready = $false
$waitUntil = (Get-Date).AddSeconds(45)
do {
    if ((Get-HealthCode $healthUrl) -eq '200') { $ready = $true; break }
    Start-Sleep -Seconds 1
} while ((Get-Date) -lt $waitUntil)

if ($ready) {
    Write-Host "HotelDruid is running at $($BaseUrl.TrimEnd('/'))/" -ForegroundColor Green
}
else {
    Write-Host 'The demo was written. The desk did not answer yet.' -ForegroundColor Yellow
    Write-Host "Log: $(Join-Path $env:ProgramData 'HotelDruid\logs\api.log')"
}
Write-Host "Export: $savedPath"
if ($Document) {
    if (-not $replaced) { throw 'The demo was not written, so the pictures were not taken.' }
    if (-not $ready) { throw 'The desk did not answer, so the pictures were not taken.' }
    Invoke-ReadmePictures -Url $BaseUrl -Root $Checkout -Dotnet $dotnet
}
if (-not $replaced) { exit 1 }
