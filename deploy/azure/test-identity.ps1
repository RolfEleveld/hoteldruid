#Requires -Version 7
<#
.SYNOPSIS
  Prove the public desk, Keycloak, and the hotel administrator belong together.

.DESCRIPTION
  Reads APP_DOMAIN, AUTH_DOMAIN, KEYCLOAK_ADMIN_USER, KEYCLOAK_ADMIN_PASSWORD,
  and HOTEL_ADMIN_USERNAME from the environment.
#>
[CmdletBinding()]
param(
    [int]$TimeoutSeconds = 600
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

foreach ($name in @('APP_DOMAIN', 'AUTH_DOMAIN', 'KEYCLOAK_ADMIN_USER', 'KEYCLOAK_ADMIN_PASSWORD', 'HOTEL_ADMIN_USERNAME')) {
    if ([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($name))) {
        throw "Set $name before running this script."
    }
}

$app = "https://$($env:APP_DOMAIN)"
$auth = "https://$($env:AUTH_DOMAIN)"
$deadline = (Get-Date).AddSeconds($TimeoutSeconds)

function Wait-Ok {
    param([string]$Url, [string]$Label)
    while ((Get-Date) -lt $deadline) {
        try {
            $response = Invoke-WebRequest -Uri $Url -Method Get -TimeoutSec 20
            if ($response.StatusCode -eq 200) {
                Write-Host "$Label is up." -ForegroundColor Green
                return $response
            }
        }
        catch {
            Write-Host "Waiting for $Label" -ForegroundColor DarkGray
        }
        Start-Sleep -Seconds 10
    }
    throw "$Label did not answer at $Url within $TimeoutSeconds seconds."
}

Wait-Ok -Url "$app/health" -Label 'Hotel health' | Out-Null

$front = $null
while ((Get-Date) -lt $deadline) {
    try {
        $front = Invoke-RestMethod -Uri "$app/api/system/identity-front" -TimeoutSec 20
        if ($front.isFront -eq $true) { break }
        Write-Host 'Identity front is not ready yet.' -ForegroundColor DarkGray
    }
    catch {
        Write-Host 'Waiting for the identity front' -ForegroundColor DarkGray
    }
    Start-Sleep -Seconds 10
    $front = $null
}
if ($null -eq $front -or $front.isFront -ne $true) {
    throw 'The hotel does not see Keycloak as its identity front.'
}
Write-Host 'The hotel sees Keycloak as its identity front.' -ForegroundColor Green

Wait-Ok -Url "$auth/realms/HotelDruid/.well-known/openid-configuration" -Label 'Keycloak discovery' | Out-Null

$tokenBody = @{
    client_id = 'admin-cli'
    grant_type = 'password'
    username = $env:KEYCLOAK_ADMIN_USER
    password = $env:KEYCLOAK_ADMIN_PASSWORD
}
$token = Invoke-RestMethod -Method Post -Uri "$auth/realms/master/protocol/openid-connect/token" -Body $tokenBody -ContentType 'application/x-www-form-urlencoded'
$headers = @{ Authorization = "Bearer $($token.access_token)" }
$users = Invoke-RestMethod -Headers $headers -Uri "$auth/admin/realms/HotelDruid/users?username=$([Uri]::EscapeDataString($env:HOTEL_ADMIN_USERNAME))&exact=true"
$hotelUser = @($users) | Where-Object { $_.username -eq $env:HOTEL_ADMIN_USERNAME } | Select-Object -First 1
if ($null -eq $hotelUser) {
    throw "Keycloak realm HotelDruid has no user $($env:HOTEL_ADMIN_USERNAME)."
}
$groups = @(Invoke-RestMethod -Headers $headers -Uri "$auth/admin/realms/HotelDruid/users/$($hotelUser.id)/groups")
$adminGroup = $groups | Where-Object { $_.name -eq 'administrator' } | Select-Object -First 1
if ($null -eq $adminGroup) {
    throw "$($env:HOTEL_ADMIN_USERNAME) is not in the administrator group."
}

Write-Host "$($env:HOTEL_ADMIN_USERNAME) is the hotel administrator. The first sign-in must set a new password and an authenticator." -ForegroundColor Green
