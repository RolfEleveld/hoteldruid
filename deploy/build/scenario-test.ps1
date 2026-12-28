#!/usr/bin/env pwsh
param(
    [string]$BaseUrl = 'https://localhost:5001',
    [string]$HealthPath = '/health',
    [switch]$RequireAuth,
    [string]$ProtectedPath = '/',
    [int]$StartupTimeoutSeconds = 60,
    [int]$PollIntervalSeconds = 2
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:CanSkipCertificateCheck = $PSVersionTable.PSVersion.Major -ge 6
$script:LegacyCertificateBypass = $false

function Enable-LegacyCertificateBypass {
    if ($script:LegacyCertificateBypass) {
        return
    }

    # Windows PowerShell 5.1 has no -SkipCertificateCheck. Trust the local
    # install certificate for this smoke process only.
    if (-not ([System.Management.Automation.PSTypeName]'HotelDruidLegacyTrust').Type) {
        Add-Type @"
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
public static class HotelDruidLegacyTrust {
    public static void Enable() {
        ServicePointManager.ServerCertificateValidationCallback =
            delegate { return true; };
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
    }
}
"@
    }

    [HotelDruidLegacyTrust]::Enable()
    $script:LegacyCertificateBypass = $true
}

function ConvertTo-HttpFallbackUrl {
    param([string]$Uri)

    if ([string]::IsNullOrWhiteSpace($Uri) -or -not $Uri.StartsWith('https://', [System.StringComparison]::OrdinalIgnoreCase)) {
        return $null
    }

    try {
        $parsed = [Uri]$Uri
        $builder = New-Object System.UriBuilder($parsed)
        $builder.Scheme = 'http'
        if ($builder.Port -eq 5001) {
            $builder.Port = 5000
        }
        elseif ($parsed.IsDefaultPort) {
            $builder.Port = 80
        }
        return $builder.Uri.AbsoluteUri
    }
    catch {
        return $null
    }
}

function Invoke-HotelWebRequest {
    param(
        [Parameter(Mandatory = $true)][string]$Uri,
        [string]$Method = 'Get',
        [int]$TimeoutSec = 0,
        [int]$MaximumRedirection = -1
    )

    $attempt = {
        param([string]$Target)

        $params = @{
            Uri             = $Target
            Method          = $Method
            UseBasicParsing = $true
        }
        if ($TimeoutSec -gt 0) {
            $params.TimeoutSec = $TimeoutSec
        }
        if ($MaximumRedirection -ge 0) {
            $params.MaximumRedirection = $MaximumRedirection
        }
        if ($script:CanSkipCertificateCheck) {
            $params.SkipCertificateCheck = $true
        }
        elseif ($Target.StartsWith('https://', [System.StringComparison]::OrdinalIgnoreCase)) {
            Enable-LegacyCertificateBypass
        }

        return Invoke-WebRequest @params
    }

    try {
        return & $attempt $Uri
    }
    catch {
        $fallback = ConvertTo-HttpFallbackUrl -Uri $Uri
        if ([string]::IsNullOrWhiteSpace($fallback)) {
            throw
        }

        return & $attempt $fallback
    }
}

function Resolve-AssetUrl {
    param(
        [Uri]$RootUri,
        [string]$AssetPath
    )

    if ([string]::IsNullOrWhiteSpace($AssetPath)) {
        return $null
    }

    $trimmed = $AssetPath.Trim()
    if ($trimmed.StartsWith('#') -or $trimmed.StartsWith('data:')) {
        return $null
    }

    if ($trimmed.StartsWith('http://') -or $trimmed.StartsWith('https://')) {
        return $null
    }

    if ($trimmed.StartsWith('//')) {
        return $null
    }

    return [Uri]::new($RootUri, $trimmed)
}

$rootUri = [Uri]::new($BaseUrl)
$healthUrl = "$BaseUrl$HealthPath"
$deadline = (Get-Date).AddSeconds($StartupTimeoutSeconds)
$healthResponse = $null

Write-Host "Waiting for health endpoint: $healthUrl" -ForegroundColor Cyan
while ((Get-Date) -lt $deadline) {
    try {
        $healthResponse = Invoke-HotelWebRequest -Uri $healthUrl -Method Get -TimeoutSec $PollIntervalSeconds
        if ($healthResponse.StatusCode -eq 200) {
            break
        }
    }
    catch {
        # App may still be starting.
    }

    Start-Sleep -Seconds $PollIntervalSeconds
}

if ($null -eq $healthResponse -or $healthResponse.StatusCode -ne 200) {
    throw "Health check failed for $healthUrl within $StartupTimeoutSeconds seconds."
}
Write-Host 'Health endpoint is healthy.' -ForegroundColor Green

$rootPageUrl = [Uri]::new($rootUri, '/')
Write-Host "Checking app shell: $rootPageUrl" -ForegroundColor Cyan
$rootPageResponse = Invoke-HotelWebRequest -Uri $rootPageUrl.AbsoluteUri -Method Get
if ($rootPageResponse.StatusCode -ne 200) {
    throw "Root page check failed with status $($rootPageResponse.StatusCode)"
}

$rootHtml = $rootPageResponse.Content
if ($rootHtml -notmatch '<div\s+id="app"') {
    throw 'Root page does not contain the Blazor app host container.'
}

$scriptMatch = [System.Text.RegularExpressions.Regex]::Match($rootHtml, '<script\s+src="([^"]*blazor\.webassembly[^"]*\.js)"')
if (-not $scriptMatch.Success) {
    throw 'Root page is missing the Blazor bootstrap script reference.'
}

$bootstrapScriptPath = $scriptMatch.Groups[1].Value
if ($bootstrapScriptPath.Contains('#[')) {
    throw "Blazor bootstrap script still contains unresolved fingerprint token: $bootstrapScriptPath"
}

$localAssetMatches = [System.Text.RegularExpressions.Regex]::Matches($rootHtml, '(?:href|src)="([^"]+)"')
$localAssetUrls = New-Object System.Collections.Generic.HashSet[string]([System.StringComparer]::OrdinalIgnoreCase)
foreach ($match in $localAssetMatches) {
    $assetRef = $match.Groups[1].Value
    $assetUrl = Resolve-AssetUrl -RootUri $rootUri -AssetPath $assetRef
    if ($null -ne $assetUrl) {
        [void]$localAssetUrls.Add($assetUrl.AbsoluteUri)
    }
}

Write-Host ("Checking {0} local static assets..." -f $localAssetUrls.Count) -ForegroundColor Cyan
foreach ($asset in $localAssetUrls) {
    $assetResponse = Invoke-HotelWebRequest -Uri $asset -Method Get
    if ($assetResponse.StatusCode -ne 200) {
        throw "Static asset check failed for $asset with status $($assetResponse.StatusCode)"
    }
}

Write-Host 'App shell and static assets are responsive.' -ForegroundColor Green

if ($RequireAuth) {
    $protectedUrl = "$BaseUrl$ProtectedPath"
    Write-Host "Checking auth gate on: $protectedUrl" -ForegroundColor Cyan
    try {
        $response = Invoke-HotelWebRequest -Uri $protectedUrl -Method Get -MaximumRedirection 0
        if ($response.StatusCode -eq 200) {
            throw 'Protected endpoint returned 200 without auth; expected redirect or unauthorized response.'
        }
    }
    catch {
        $webResponse = $_.Exception.Response
        if ($null -eq $webResponse) {
            throw
        }

        $statusCode = [int]$webResponse.StatusCode
        if (($statusCode -ne 401) -and ($statusCode -ne 403) -and ($statusCode -ne 302)) {
            throw "Unexpected auth response code: $statusCode"
        }
    }

    Write-Host 'Auth gate behavior looks valid.' -ForegroundColor Green
}

Write-Host 'Scenario tests completed successfully.' -ForegroundColor Green
