#Requires -Version 7
<#
.SYNOPSIS
  Deploy HotelDruid as one Azure Container Instance group.

.DESCRIPTION
  One set of environment variables. The script creates the file shares,
  writes the Keycloak realm with the hotel administrator, and creates the
  container group from container-group.yml.

  The hotel writes only to the file share. Keycloak uses its own database.
  KC_DB is the engine of that database: postgres, mysql, or mssql.
  Point both DNS names at <ACI_DNS_LABEL>.<AZURE_LOCATION>.azurecontainer.io
  before the first run, so Let's Encrypt can reach port 80.

.NOTES
  Required environment variables:
    AZURE_RESOURCE_GROUP, AZURE_LOCATION, ACI_NAME, ACI_DNS_LABEL
    REGISTRY, REGISTRY_USERNAME, REGISTRY_PASSWORD
    HOTELDRUID_IMAGE, PROXY_IMAGE
    APP_DOMAIN, AUTH_DOMAIN, CERTBOT_EMAIL
    KC_DB, KC_DB_URL, KC_DB_USERNAME, KC_DB_PASSWORD
    KEYCLOAK_ADMIN_USER, KEYCLOAK_ADMIN_PASSWORD
    HOTEL_ADMIN_USERNAME, HOTEL_ADMIN_EMAIL, HOTEL_ADMIN_INITIAL_PASSWORD
    STORAGE_ACCOUNT, STORAGE_KEY
    HOTEL_DATA_SHARE, CERTS_SHARE, KEYCLOAK_IMPORT_SHARE

  Optional:
    ADMIN_ALLOW_CIDR   address allowed to open the Keycloak console
#>
[CmdletBinding()]
param(
    [switch]$SkipTest,
    [switch]$KeepImportPassword
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$names = @(
    'AZURE_RESOURCE_GROUP', 'AZURE_LOCATION', 'ACI_NAME', 'ACI_DNS_LABEL',
    'REGISTRY', 'REGISTRY_USERNAME', 'REGISTRY_PASSWORD',
    'HOTELDRUID_IMAGE', 'PROXY_IMAGE',
    'APP_DOMAIN', 'AUTH_DOMAIN', 'CERTBOT_EMAIL',
    'KC_DB', 'KC_DB_URL', 'KC_DB_USERNAME', 'KC_DB_PASSWORD',
    'KEYCLOAK_ADMIN_USER', 'KEYCLOAK_ADMIN_PASSWORD',
    'HOTEL_ADMIN_USERNAME', 'HOTEL_ADMIN_EMAIL', 'HOTEL_ADMIN_INITIAL_PASSWORD',
    'STORAGE_ACCOUNT', 'STORAGE_KEY',
    'HOTEL_DATA_SHARE', 'CERTS_SHARE', 'KEYCLOAK_IMPORT_SHARE'
)
foreach ($name in $names) {
    if ([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($name))) {
        throw "Set $name before running this script."
    }
}
if ([string]::IsNullOrWhiteSpace($env:ADMIN_ALLOW_CIDR)) {
    $env:ADMIN_ALLOW_CIDR = ''
}

function New-HotelRealmFile {
    param([string]$Path, [switch]$WithoutPassword)
    $source = Join-Path $PSScriptRoot '..\container\keycloak\hoteldruid-realm.json'
    $realm = Get-Content -Raw $source | ConvertFrom-Json
    foreach ($client in $realm.clients) {
        if ($client.clientId -ne 'HotelDruid-api' -and $client.clientId -ne 'HotelDruid-desk') { continue }
        $redirects = @("https://$($env:APP_DOMAIN)/*")
        if ($client.clientId -eq 'HotelDruid-desk') {
            $redirects += "https://$($env:APP_DOMAIN)/authentication/login-callback"
        }
        foreach ($redirect in $redirects) {
            if ($client.redirectUris -notcontains $redirect) {
                $client.redirectUris = @($client.redirectUris) + $redirect
            }
        }
    }
    $user = [ordered]@{
        username = $env:HOTEL_ADMIN_USERNAME
        email = $env:HOTEL_ADMIN_EMAIL
        enabled = $true
        emailVerified = $true
        requiredActions = @('UPDATE_PASSWORD', 'CONFIGURE_TOTP')
    }
    if (-not $WithoutPassword) {
        $user.credentials = @(
            [ordered]@{
                type = 'password'
                value = $env:HOTEL_ADMIN_INITIAL_PASSWORD
                temporary = $true
            }
        )
    }
    $realm | Add-Member -NotePropertyName users -NotePropertyValue @([pscustomobject]$user) -Force
    $realm | ConvertTo-Json -Depth 30 | Set-Content -Path $Path -Encoding utf8
}

$here = $PSScriptRoot
$rendered = Join-Path ([System.IO.Path]::GetTempPath()) "hoteldruid-$($env:ACI_NAME).yml"
$realmFile = Join-Path ([System.IO.Path]::GetTempPath()) "hoteldruid-realm-$($env:ACI_NAME).json"
try {
    foreach ($share in @($env:HOTEL_DATA_SHARE, $env:CERTS_SHARE, $env:KEYCLOAK_IMPORT_SHARE)) {
        az storage share create --name $share --account-name $env:STORAGE_ACCOUNT --account-key $env:STORAGE_KEY --only-show-errors | Out-Null
    }

    New-HotelRealmFile -Path $realmFile
    az storage file upload --share-name $env:KEYCLOAK_IMPORT_SHARE --source $realmFile --path 'hoteldruid-realm.json' `
        --account-name $env:STORAGE_ACCOUNT --account-key $env:STORAGE_KEY --only-show-errors | Out-Null

    $yaml = Get-Content -Raw (Join-Path $here 'container-group.yml')
    $map = [ordered]@{
        '<LOCATION>' = $env:AZURE_LOCATION
        '<ACI_NAME>' = $env:ACI_NAME
        '<ACI_DNS_LABEL>' = $env:ACI_DNS_LABEL
        '<REGISTRY>' = $env:REGISTRY
        '<REGISTRY_USERNAME>' = $env:REGISTRY_USERNAME
        '<REGISTRY_PASSWORD>' = $env:REGISTRY_PASSWORD
        '<HOTELDRUID_IMAGE>' = $env:HOTELDRUID_IMAGE
        '<PROXY_IMAGE>' = $env:PROXY_IMAGE
        '<APP_DOMAIN>' = $env:APP_DOMAIN
        '<AUTH_DOMAIN>' = $env:AUTH_DOMAIN
        '<CERTBOT_EMAIL>' = $env:CERTBOT_EMAIL
        '<ADMIN_ALLOW_CIDR>' = $env:ADMIN_ALLOW_CIDR
        '<KEYCLOAK_ADMIN_USER>' = $env:KEYCLOAK_ADMIN_USER
        '<KEYCLOAK_ADMIN_PASSWORD>' = $env:KEYCLOAK_ADMIN_PASSWORD
        '<KC_DB>' = $env:KC_DB
        '<KC_DB_URL>' = $env:KC_DB_URL
        '<KC_DB_USERNAME>' = $env:KC_DB_USERNAME
        '<KC_DB_PASSWORD>' = $env:KC_DB_PASSWORD
        '<STORAGE_ACCOUNT>' = $env:STORAGE_ACCOUNT
        '<STORAGE_KEY>' = $env:STORAGE_KEY
        '<HOTEL_DATA_SHARE>' = $env:HOTEL_DATA_SHARE
        '<CERTS_SHARE>' = $env:CERTS_SHARE
        '<KEYCLOAK_IMPORT_SHARE>' = $env:KEYCLOAK_IMPORT_SHARE
        '<IDENTITY_ADMINS>' = (@($env:HOTEL_ADMIN_USERNAME, $env:HOTEL_ADMIN_EMAIL) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }) -join ','
    }
    foreach ($key in $map.Keys) {
        $yaml = $yaml.Replace($key, $map[$key])
    }
    if ($yaml -match '<[A-Z_]+>') {
        throw "The container group file still has an empty placeholder: $($Matches[0])"
    }
    Set-Content -Path $rendered -Value $yaml -Encoding utf8

    $fqdn = "$($env:ACI_DNS_LABEL).$($env:AZURE_LOCATION).azurecontainer.io"
    Write-Host "DNS for $($env:APP_DOMAIN) and $($env:AUTH_DOMAIN) must point at $fqdn" -ForegroundColor Cyan

    az container create --resource-group $env:AZURE_RESOURCE_GROUP --file $rendered --only-show-errors
    if ($LASTEXITCODE -ne 0) { throw "az container create failed with exit code $LASTEXITCODE" }

    if (-not $SkipTest) {
        & (Join-Path $here 'test-identity.ps1')
        if (-not $KeepImportPassword) {
            New-HotelRealmFile -Path $realmFile -WithoutPassword
            az storage file upload --share-name $env:KEYCLOAK_IMPORT_SHARE --source $realmFile --path 'hoteldruid-realm.json' `
                --account-name $env:STORAGE_ACCOUNT --account-key $env:STORAGE_KEY --only-show-errors | Out-Null
            Write-Host 'Removed the initial hotel password from the import share.' -ForegroundColor Green
        }
    }
}
finally {
    Remove-Item -Force -ErrorAction SilentlyContinue $rendered, $realmFile
}
