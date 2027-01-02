#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Run all HotelDruid tests (unit, integration).
.DESCRIPTION
    Runs all test projects and generates reports in artifacts/test-results.
.EXAMPLE
    ./test.ps1
    ./test.ps1 -OpenDashboard
    ./test.ps1 -Filter "FileKeyValueStore"
    ./test.ps1 -Performance
#>
param(
    [switch]$OpenDashboard,
    [switch]$Clean,
    [string]$Filter = "",
    [string]$Configuration = "Debug",
    [switch]$RunSmoke,
    [string]$SmokeBaseUrl = "https://localhost:5001",
    [switch]$Performance
)

$repoRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$artifactDir = Join-Path (Join-Path $repoRoot 'artifacts') 'test-results'
New-Item -ItemType Directory -Path $artifactDir -Force | Out-Null

Write-Host "Running all tests..."
$testProjects = @(
    'tests/HotelDruid.Api.Tests/HotelDruid.Api.Tests.csproj',
    'tests/HotelDruid.Client.Tests/HotelDruid.Client.Tests.csproj',
    'tests/HotelDruid.Migration.Tests/HotelDruid.Migration.Tests.csproj',
    'tests/HotelDruid.Manager.Tests/HotelDruid.Manager.Tests.csproj',
    'tests/HotelDruid.Mcp.Tests/HotelDruid.Mcp.Tests.csproj',
    'tests/HotelDruid.Pat.Tests/HotelDruid.Pat.Tests.csproj',
    'tests/HotelDruid.Channels.Tests/HotelDruid.Channels.Tests.csproj',
    'tests/HotelDruid.Channels.Host.Tests/HotelDruid.Channels.Host.Tests.csproj',
    'tests/HotelDruid.Billing.FatturaPA.Tests/HotelDruid.Billing.FatturaPA.Tests.csproj',
    'tests/HotelDruid.Compliance.Italy.Tests/HotelDruid.Compliance.Italy.Tests.csproj',
    'tests/HotelDruid.Compliance.Germany.Tests/HotelDruid.Compliance.Germany.Tests.csproj',
    'tests/HotelDruid.Compliance.Spain.Tests/HotelDruid.Compliance.Spain.Tests.csproj',
    'tests/HotelDruid.Compliance.Switzerland.Tests/HotelDruid.Compliance.Switzerland.Tests.csproj',
    'tests/HotelDruid.Compliance.Austria.Tests/HotelDruid.Compliance.Austria.Tests.csproj',
    'tests/HotelDruid.Compliance.UnitedKingdom.Tests/HotelDruid.Compliance.UnitedKingdom.Tests.csproj',
    'tests/HotelDruid.Playwright.Tests/HotelDruid.Playwright.Tests.csproj'
)

function Install-PlaywrightChromium([string]$Configuration) {
    $playwrightProject = 'tests/HotelDruid.Playwright.Tests/HotelDruid.Playwright.Tests.csproj'
    Write-Host "Installing Playwright Chromium for the booking-finance browser tests..." -ForegroundColor Cyan
    dotnet build $playwrightProject -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed for $playwrightProject (exit $LASTEXITCODE)" }

    $playwrightScript = Get-ChildItem -Path (Join-Path $repoRoot 'tests/HotelDruid.Playwright.Tests/bin') -Recurse -Filter 'playwright.ps1' |
        Where-Object { $_.Directory.Name -eq 'net10.0' -and $_.FullName -match [regex]::Escape([string]$Configuration) } |
        Select-Object -First 1
    if (-not $playwrightScript) {
        throw "playwright.ps1 was not found under tests/HotelDruid.Playwright.Tests/bin."
    }

    $installArgs = @('install', 'chromium')
    if ($IsLinux -eq $true) { $installArgs = @('install', '--with-deps', 'chromium') }
    & $playwrightScript.FullName @installArgs
    if ($LASTEXITCODE -ne 0 -and $IsLinux -eq $true) {
        Write-Host "Playwright --with-deps failed; installing Chromium without OS packages." -ForegroundColor Yellow
        & $playwrightScript.FullName install chromium
    }
    if ($LASTEXITCODE -ne 0) { throw "Playwright Chromium install exited with code $LASTEXITCODE." }
}

if ($Clean) {
    Write-Host "Cleaning previous test outputs..." -ForegroundColor Cyan
    Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $artifactDir
    New-Item -ItemType Directory -Path $artifactDir -Force | Out-Null

    Push-Location $repoRoot
    try {
        foreach ($proj in $testProjects) {
            dotnet clean $proj -c $Configuration --nologo
            if ($LASTEXITCODE -ne 0) { throw "dotnet clean failed for $proj (exit $LASTEXITCODE)" }
        }
    } finally { Pop-Location }
}

Install-PlaywrightChromium $Configuration

foreach ($proj in $testProjects) {
    $projectName = [System.IO.Path]::GetFileNameWithoutExtension((Split-Path $proj -Leaf))
    $testArgs = @(
        'test',
        $proj,
        '-c', $Configuration,
        '--logger', "trx;LogFileName=$projectName.trx",
        '--results-directory', $artifactDir
    )

    if ($Filter) {
        $testArgs += @('--filter', $Filter)
    }

    dotnet @testArgs
    if ($LASTEXITCODE -ne 0) { throw "dotnet test failed for $proj (exit $LASTEXITCODE)" }
}

dotnet build-server shutdown | Out-Null

if ($RunSmoke) {
    Write-Host "Running smoke tests against $SmokeBaseUrl..." -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot 'scenario-test.ps1') -BaseUrl $SmokeBaseUrl
    if ($LASTEXITCODE -ne 0) {
        throw "Smoke tests failed (exit $LASTEXITCODE)"
    }
}

if ($Performance) {
    Write-Host "Running the Belvedere and Demo Beachfront performance measure..." -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot 'performance.ps1')
    if ($LASTEXITCODE -ne 0) {
        throw "Performance measure failed (exit $LASTEXITCODE)"
    }
}

Write-Host "Test results in $artifactDir"
if ($OpenDashboard) {
    # Optionally open a dashboard/report if available
    Write-Host "(Dashboard opening not implemented)"
}
