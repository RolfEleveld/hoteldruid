<#
.SYNOPSIS
  Stage 1 — Build and assemble HotelDruid for local development.

.DESCRIPTION
  Restores packages, publishes the Blazor client and the API, copies client files
  into the API wwwroot, then reads the static asset manifest to create non-fingerprinted
    file aliases. It also generates CycloneDX SBOM artifacts for the deployable
    projects. This lets UseStaticFiles() serve dotnet.js, dotnet.native.js, etc.
    without needing MapStaticAssets() or a slow double-publish.


    Artifacts land in:
        artifacts\client\  - raw Blazor client publish output
        artifacts\api\     - API publish output (with client embedded in wwwroot)
        artifacts\sbom\    - CycloneDX SBOM JSON files
        artifacts\HotelDruid-package.zip - deployable package (always created)


    Run this whenever you change source code. Follow with deploy.ps1 to start the app.
    This package expects the ASP.NET Core runtime. The copy folder, which carries
    its own runtime, is package-selfcontained.ps1.

.EXAMPLE
  .\deploy\build\build.ps1              # Debug build
  .\deploy\build\build.ps1 -Clean      # Clean then build
#>

param(
    [ValidateSet('Debug','Release')]
    [string]$Configuration = 'Debug',
    [switch]$Clean
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root      = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent

function Get-PipelineVersionArguments {
    $number = [string]$env:HOTELDRUID_BUILD_NUMBER
    if ([string]::IsNullOrWhiteSpace($number)) { return @() }
    if ($number -notmatch '^\d+$') { throw "HOTELDRUID_BUILD_NUMBER must be a whole number. It was '$number'." }
    [xml]$xml = Get-Content -Path (Join-Path $root 'Directory.Build.props')
    $base = [string]$xml.Project.PropertyGroup.Version
    if ([string]::IsNullOrWhiteSpace($base)) { throw 'Directory.Build.props has no Version.' }
    $arguments = @(
        "-p:InformationalVersion=$base.$number",
        '-p:IncludeSourceRevisionInInformationalVersion=false'
    )
    if ([int64]$number -le 65535) {
        $arguments += "-p:FileVersion=$base.$number"
    }
    return $arguments
}

$versionArguments = Get-PipelineVersionArguments
$clientOut = Join-Path $root 'artifacts\client'
$apiOut    = Join-Path $root 'artifacts\api'
$sbomOut   = Join-Path $root 'artifacts\sbom'
$toolPath  = Join-Path $root '.tools\cyclonedx'
$toolExe   = Join-Path $toolPath 'dotnet-CycloneDX.exe'

function Ensure-Dir([string]$d) { if (-not (Test-Path $d)) { New-Item -ItemType Directory -Path $d | Out-Null } }

function Stop-LockingApiHost {
    $apiDll = Join-Path $apiOut 'HotelDruid.Api.dll'
    $apiOutPattern = [regex]::Escape($apiOut)
    $apiDllPattern = [regex]::Escape($apiDll)
    $apiEntryPattern = [regex]::Escape('HotelDruid.Api.dll')

    $dotnetProcesses = Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" -ErrorAction SilentlyContinue |
        Where-Object {
            $cmd = $_.CommandLine
            $cmd -and ($cmd -match $apiOutPattern -or $cmd -match $apiDllPattern -or $cmd -match $apiEntryPattern)
        }

    if (-not $dotnetProcesses) {
        return
    }

    Write-Host "Stopping running API process(es) that lock artifacts..." -ForegroundColor Yellow
    foreach ($process in $dotnetProcesses) {
        try {
            Stop-Process -Id $process.ProcessId -Force -ErrorAction Stop
            Wait-Process -Id $process.ProcessId -ErrorAction SilentlyContinue
            Write-Host "  Stopped dotnet process $($process.ProcessId)" -ForegroundColor DarkGray
        } catch {
            Write-Warning "Unable to stop dotnet process $($process.ProcessId): $($_.Exception.Message)"
        }
    }
}

function Ensure-CycloneDxTool {
    Ensure-Dir $toolPath

    if (Test-Path $toolExe) {
        return
    }

    Write-Host "Installing CycloneDX .NET tool..." -ForegroundColor Cyan
    dotnet tool install --tool-path $toolPath cyclonedx --version 6.2.0 --ignore-failed-sources
    if ($LASTEXITCODE -ne 0) { throw "dotnet tool install failed for cyclonedx (exit $LASTEXITCODE)" }
}

function Get-SolutionVersion {
    $propsPath = Join-Path $root 'Directory.Build.props'
    [xml]$props = Get-Content -Path $propsPath
    return [string]$props.Project.PropertyGroup.Version
}

function New-Sbom([string]$projectPath, [string]$fileName, [string]$componentName) {
    $arguments = @(
        $projectPath
        '--output', $sbomOut
        '--filename', $fileName
        '--output-format', 'Json'
        '--configuration', $Configuration
        '--disable-package-restore'
        '--include-project-references'
        '--exclude-test-projects'
        '--no-serial-number'
        '--set-name', $componentName
        '--set-version', (Get-SolutionVersion)
    )

    & $toolExe @arguments

    if ($LASTEXITCODE -ne 0) { throw "CycloneDX generation failed for $projectPath (exit $LASTEXITCODE)" }
}

# 0. Optional clean
if ($Clean) {
    Write-Host "Cleaning previous build outputs..." -ForegroundColor Cyan
    $packagePath = Join-Path $root 'artifacts\HotelDruid-package.zip'
    Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $clientOut, $apiOut, $sbomOut
    if (Test-Path $packagePath) {
        Remove-Item -Force -ErrorAction SilentlyContinue $packagePath
    }

    Push-Location $root
    try {
        $cleanProjects = @(
            'src/HotelDruid.Shared/HotelDruid.Shared.csproj',
            'src/HotelDruid.Client/HotelDruid.Client.csproj',
            'src/HotelDruid.Api/HotelDruid.Api.csproj'
        )

        foreach ($project in $cleanProjects) {
            # Clean evaluates the project, so stale assets (e.g. after an SDK update) must be restored first.
            dotnet restore $project --nologo | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "dotnet restore before clean failed for $project (exit $LASTEXITCODE)" }
            dotnet clean $project -c $Configuration --nologo
            if ($LASTEXITCODE -ne 0) { throw "dotnet clean failed for $project (exit $LASTEXITCODE)" }
        }
    } finally { Pop-Location }
}

# 1. Restore
Write-Host "`n[1/6] Restoring packages..." -ForegroundColor Cyan
Push-Location $root
try {
    # HotelDruid.slnx currently only contains folders, so restore concrete projects.
    $restoreProjects = @(
        'src/HotelDruid.Client/HotelDruid.Client.csproj',
        'src/HotelDruid.Pat/HotelDruid.Pat.csproj',
        'components/channels/HotelDruid.Channels/HotelDruid.Channels.csproj',
        'components/channels/HotelDruid.Channels.Agent/HotelDruid.Channels.Agent.csproj',
        'components/channels/HotelDruid.Channels.Host.Core/HotelDruid.Channels.Host.Core.csproj',
        'components/channels/HotelDruid.Channels.OtaXml/HotelDruid.Channels.OtaXml.csproj',
        'components/channels/HotelDruid.Channels.BookingCom/HotelDruid.Channels.BookingCom.csproj',
        'components/channels/HotelDruid.Channels.Google/HotelDruid.Channels.Google.csproj',
        'components/channels/HotelDruid.Channels.Expedia/HotelDruid.Channels.Expedia.csproj',
        'components/channels/HotelDruid.Channels.Airbnb/HotelDruid.Channels.Airbnb.csproj',
        'components/channels/HotelDruid.Channels.Website/HotelDruid.Channels.Website.csproj',
        'components/channels/HotelDruid.Channels.Host/HotelDruid.Channels.Host.csproj',
        'components/extensions/HotelDruid.Extensions.SecureStorage/HotelDruid.Extensions.SecureStorage.csproj',
        'components/extensions/HotelDruid.Extensions.Tls/HotelDruid.Extensions.Tls.csproj',
        'src/HotelDruid.Api/HotelDruid.Api.csproj'
    )

    foreach ($project in $restoreProjects) {
        dotnet restore $project --nologo 2>&1 | Where-Object { $_ -notmatch 'up-to-date' }
        if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed for $project (exit $LASTEXITCODE)" }
    }
} finally { Pop-Location }

Write-Host "`nBuilding the hosted channel agent..." -ForegroundColor Cyan
Push-Location $root
try {
    dotnet build components/channels/HotelDruid.Channels.Host/HotelDruid.Channels.Host.csproj -c $Configuration --nologo @versionArguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet build channels host failed (exit $LASTEXITCODE)" }
} finally { Pop-Location }

# 2. Publish Client
Write-Host "`n[2/6] Publishing Blazor client..." -ForegroundColor Cyan
Push-Location $root
try {
    dotnet publish src/HotelDruid.Client -c $Configuration -o $clientOut --no-restore --nologo @versionArguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish client failed (exit $LASTEXITCODE)" }
} finally { Pop-Location }

# 3. Publish API
Write-Host "`n[3/6] Publishing API..." -ForegroundColor Cyan
Stop-LockingApiHost
Push-Location $root
try {
    dotnet publish src/HotelDruid.Api -c $Configuration -o $apiOut --no-restore --nologo @versionArguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish API failed (exit $LASTEXITCODE)" }
} finally { Pop-Location }

# 4. Embed client into API wwwroot + create non-fingerprinted aliases
Write-Host "`n[4/6] Embedding client into API wwwroot..." -ForegroundColor Cyan

$wwwroot   = Join-Path $apiOut 'wwwroot'
$clientWww = Join-Path $clientOut 'wwwroot'

Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $wwwroot
Ensure-Dir $wwwroot

if (Test-Path $clientWww) {
    Copy-Item -Path (Join-Path $clientWww '*') -Destination $wwwroot -Recurse -Force
} else {
    Copy-Item -Path (Join-Path $clientOut '*') -Destination $wwwroot -Recurse -Force
}

if (-not (Test-Path (Join-Path $wwwroot 'index.html'))) {
    throw "index.html not found in $wwwroot. Check client publish output."
}

# Resolve blazor.webassembly#[.{fingerprint}].js token in index.html
$indexHtml = Join-Path $wwwroot 'index.html'
$content   = Get-Content $indexHtml -Raw
$frameworkDir = Join-Path $wwwroot '_framework'
$bwJs = Get-ChildItem $frameworkDir -Filter 'blazor.webassembly.*.js' |
    Where-Object { $_.Name -notmatch '\.(br|gz)$' } | Select-Object -First 1
if ($bwJs) {
    if ($bwJs.BaseName -match '^blazor\.webassembly\.(.+)$') { $fp = ".$($Matches[1])" } else { $fp = '' }
    $resolved = $content -replace '#\[\.{fingerprint}\]', $fp
    if ($resolved -ne $content) {
        Set-Content $indexHtml $resolved -NoNewline
        Write-Host "  index.html: blazor.webassembly$fp.js" -ForegroundColor DarkGray
    }
} else {
    Write-Warning "blazor.webassembly.*.js not found - fingerprint token not resolved."
}

# Read the static asset manifest to create non-fingerprinted file aliases.
# .NET 10 publishes only fingerprinted files (dotnet.abc123.js) but the bootstrapper
# requests the plain names (dotnet.js). We copy the real file under the plain name so
# UseStaticFiles() can serve it without MapStaticAssets().
$manifestPath = Join-Path $clientOut 'HotelDruid.Client.staticwebassets.endpoints.json'
if (Test-Path $manifestPath) {
    $manifest = Get-Content $manifestPath -Raw | ConvertFrom-Json

    $aliases = $manifest.Endpoints | Where-Object {
        $_.Route -and $_.AssetFile -and
        $_.Route -ne $_.AssetFile -and
        $_.Route -notmatch '\.[a-z0-9]{8,12}\.' -and
        $_.AssetFile -notmatch '\.(br|gz)$' -and
        (-not $_.Selectors -or $_.Selectors.Count -eq 0)
    }

    $aliasCount = 0
    foreach ($ep in $aliases) {
        $dest = Join-Path $wwwroot ($ep.Route -replace '/', '\')
        $src  = Join-Path $wwwroot ($ep.AssetFile -replace '/', '\')
        if ((Test-Path $src) -and -not (Test-Path $dest)) {
            Copy-Item $src $dest
            $aliasCount++
        }
    }
    Write-Host "  Created $aliasCount non-fingerprinted file aliases from manifest." -ForegroundColor DarkGray
} else {
    Write-Warning "Client manifest not found at $manifestPath - dotnet.js aliases NOT created."
}

# 5. Generate SBOM artifacts
Write-Host "`n[5/6] Generating SBOM artifacts..." -ForegroundColor Cyan
Ensure-Dir $sbomOut
Ensure-CycloneDxTool

New-Sbom -projectPath (Join-Path $root 'src/HotelDruid.Api/HotelDruid.Api.csproj') `
    -fileName 'HotelDruid.Api.sbom.cdx.json' `
    -componentName 'HotelDruid.Api'

New-Sbom -projectPath (Join-Path $root 'src/HotelDruid.Client/HotelDruid.Client.csproj') `
    -fileName 'HotelDruid.Client.sbom.cdx.json' `
    -componentName 'HotelDruid.Client'

# Optional country compliance packs ship beside the API but are not referenced by it,
# so each pack gets its own SBOM covering its dependencies.
$compliancePacks = Get-ChildItem -Path (Join-Path $root 'src') -Directory -Filter 'HotelDruid.Compliance.*' | Sort-Object Name
foreach ($pack in $compliancePacks) {
    $packProject = Join-Path $pack.FullName ($pack.Name + '.csproj')
    if (-not (Test-Path $packProject)) { continue }
    dotnet restore $packProject --nologo | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed for $($pack.Name) (exit $LASTEXITCODE)" }
    New-Sbom -projectPath $packProject `
        -fileName ($pack.Name + '.sbom.cdx.json') `
        -componentName $pack.Name
}

# The German pack bundles the DejaVu Sans font (Bitstream Vera license) as an embedded resource.
$germanySbom = Join-Path $sbomOut 'HotelDruid.Compliance.Germany.sbom.cdx.json'
if (Test-Path $germanySbom) {
    $bom = Get-Content $germanySbom -Raw | ConvertFrom-Json
    $fontPath = Join-Path $root 'src/HotelDruid.Compliance.Germany/Resources/DejaVuSans.ttf'
    $fontHash = (Get-FileHash -Path $fontPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $font = [ordered]@{
        type = 'file'
        'bom-ref' = 'file:src/HotelDruid.Compliance.Germany/Resources/DejaVuSans.ttf'
        name = 'DejaVuSans.ttf'
        description = 'DejaVu Sans font embedded in HotelDruid.Compliance.Germany for ZUGFeRD PDF/A-3b invoices.'
        hashes = @([ordered]@{ alg = 'SHA-256'; content = $fontHash })
        licenses = @([ordered]@{ license = [ordered]@{ name = 'Bitstream Vera Fonts License' } })
        properties = @([ordered]@{ name = 'hoteldruid:bundled-in'; value = 'HotelDruid.Compliance.Germany' })
    }
    $components = @()
    if ($bom.PSObject.Properties['components'] -and $bom.components) { $components = @($bom.components) }
    $components += [pscustomobject]$font
    if ($bom.PSObject.Properties['components']) { $bom.components = $components } else { $bom | Add-Member -NotePropertyName components -NotePropertyValue $components }
    $bom | ConvertTo-Json -Depth 100 | Set-Content -Path $germanySbom -Encoding utf8
}

Write-Host "   SBOM artifacts: $sbomOut" -ForegroundColor DarkGray

# 6. Create deployment package (zip)
Write-Host "`n[6/6] Creating deployment package..." -ForegroundColor Cyan
$desktopDir = Join-Path $PSScriptRoot 'desktop'
if (-not (Test-Path (Join-Path $desktopDir 'HotelDruid.ps1'))) {
    throw "Desktop launcher not found at $desktopDir"
}
Copy-Item -Path (Join-Path $desktopDir '*') -Destination $apiOut -Force
Copy-Item -Path (Join-Path $PSScriptRoot 'desk-certificate.ps1') -Destination $apiOut -Force
$managerOut = Join-Path $apiOut 'manager'
Ensure-Dir $managerOut
& dotnet publish (Join-Path $root 'src/HotelDruid.Manager/HotelDruid.Manager.csproj') -c $Configuration -o $managerOut @versionArguments --nologo
if ($LASTEXITCODE -ne 0) { throw "Manager publish failed (exit $LASTEXITCODE)." }
$patOut = Join-Path $apiOut 'pat'
Ensure-Dir $patOut
Copy-Item -Path (Join-Path $apiOut 'HotelDruid.Pat.dll') -Destination $patOut -Force
$channelsOut = Join-Path $apiOut 'channels'
Ensure-Dir $channelsOut
& dotnet publish (Join-Path $root 'components/channels/HotelDruid.Channels.Agent/HotelDruid.Channels.Agent.csproj') -c $Configuration -o $channelsOut @versionArguments --nologo
if ($LASTEXITCODE -ne 0) { throw "Channel agent publish failed (exit $LASTEXITCODE)." }
& dotnet publish (Join-Path $root 'components/channels/HotelDruid.Channels.Website/HotelDruid.Channels.Website.csproj') -c $Configuration -o $channelsOut @versionArguments --nologo
if ($LASTEXITCODE -ne 0) { throw "Hotel website widget publish failed (exit $LASTEXITCODE)." }
Copy-Item -Path (Join-Path $apiOut 'HotelDruid.Channels.dll') -Destination $channelsOut -Force
Write-Host "  Copied the desktop launcher, the Manager, the PAT add-on, and the channel agent into the package." -ForegroundColor DarkGray
$packagePath = Join-Path $root 'artifacts\HotelDruid-package.zip'
if (Test-Path $packagePath) { Remove-Item $packagePath -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($apiOut, $packagePath)
Write-Host "Created deployment package: $packagePath" -ForegroundColor Green

Write-Host "`nBuild complete ($Configuration)." -ForegroundColor Green
Write-Host "   API artifacts : $apiOut"
Write-Host "   Client in     : $wwwroot"
Write-Host "   SBOM artifacts: $sbomOut"
Write-Host "`nRun the app with:"
Write-Host "   .\deploy\build\deploy.ps1" -ForegroundColor Yellow

