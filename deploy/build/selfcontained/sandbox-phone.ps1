<#
.SYNOPSIS
  Inside Windows Sandbox, start the hotel on every address and publish that address to the host.
#>
param(
    [string]$Source = 'C:\HotelDruidApp',
    [string]$ResultDir = 'C:\HotelDruidResult'
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $ResultDir | Out-Null
$log = Join-Path $ResultDir 'setup.log'

function Write-Step([string]$Message) {
    $line = '{0}  {1}' -f (Get-Date -Format 'HH:mm:ss'), $Message
    Write-Host $line
    Add-Content -Path $log -Value $line -Encoding UTF8
}

try {
    $dest = 'C:\HotelDruid'
    Write-Step "Copying $Source to $dest"
    if (Test-Path $dest) { Remove-Item -Recurse -Force $dest }
    New-Item -ItemType Directory -Path $dest | Out-Null
    & robocopy.exe $Source $dest /E /NFL /NDL /NJH /NJS /nc /ns /np | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Copying the hotel failed (robocopy $LASTEXITCODE)." }

    $exe = Join-Path $dest 'HotelDruid.Api.exe'
    if (-not (Test-Path $exe)) { throw "HotelDruid.Api.exe was not copied to $dest." }

    $data = Join-Path $ResultDir 'data'
    $logs = Join-Path $ResultDir 'logs'
    New-Item -ItemType Directory -Force -Path $data, $logs | Out-Null

    $scenario = Join-Path $dest 'HotelDruid.Scenario.exe'
    if (-not (Test-Path $scenario)) { $scenario = 'C:\HotelDruidScenario\HotelDruid.Scenario.exe' }
    if (-not (Test-Path $scenario)) { throw 'HotelDruid.Scenario.exe was not in the Windows all-in-one.' }
    $today = Get-Date
    $start = $today.AddYears(-5).ToString('yyyy-MM-dd')
    $end = $today.AddMonths(6).ToString('yyyy-MM-dd')
    Write-Step "Writing Hotel Belvedere from $start through $end"
    & $scenario --data-root $data --replace --start $start --end $end --rooms 20 --occupancy 0.67 --seed 20261114
    if ($LASTEXITCODE -ne 0) { throw "Hotel Belvedere was not written (exit $LASTEXITCODE)." }

    $address = @(Get-NetIPAddress -AddressFamily IPv4 |
        Where-Object { $_.IPAddress -notlike '127.*' } |
        Select-Object -ExpandProperty IPAddress)
    if ($address.Count -eq 0) { throw 'The sandbox has no network address.' }
    Set-Content -Path (Join-Path $ResultDir 'ip.txt') -Value $address[0] -Encoding ASCII
    Write-Step "Sandbox address $($address[0])"

    $names = New-Object System.Collections.Generic.List[string]
    $names.Add('localhost')
    $names.Add('127.0.0.1')
    foreach ($item in $address) { if ($item) { $names.Add($item) } }
    $nameFile = Join-Path $ResultDir 'addresses.txt'
    if (Test-Path $nameFile) {
        foreach ($line in @(Get-Content -Path $nameFile)) {
            $value = $line.Trim()
            if ($value -and -not $names.Contains($value)) { $names.Add($value) }
        }
    }

    $passwordFile = Join-Path $ResultDir 'password.txt'
    if (Test-Path $passwordFile) {
        $passwordText = (Get-Content -Path $passwordFile -Raw).Trim()
    }
    else {
        $passwordText = [guid]::NewGuid().ToString('N')
        Set-Content -Path $passwordFile -Value $passwordText -Encoding ASCII
    }
    $password = ConvertTo-SecureString -String $passwordText -Force -AsPlainText
    $authorityPath = Join-Path $ResultDir 'authority.pfx'
    if (Test-Path $authorityPath) {
        $authority = Import-PfxCertificate -FilePath $authorityPath -CertStoreLocation 'Cert:\CurrentUser\My' -Password $password
        Write-Step 'Using the sandbox certificate the phone already trusts.'
    }
    else {
        Write-Step 'Creating the sandbox certificate.'
        $authority = New-SelfSignedCertificate `
            -Type Custom `
            -Subject 'CN=HotelDruid sandbox' `
            -CertStoreLocation 'Cert:\CurrentUser\My' `
            -KeyUsage CertSign, CRLSign, DigitalSignature `
            -KeyUsageProperty Sign `
            -TextExtension @('2.5.29.19={critical}{text}CA=true&pathlength=0') `
            -NotAfter (Get-Date).AddYears(2) `
            -FriendlyName 'HotelDruid sandbox'
        Export-PfxCertificate -Cert $authority -FilePath $authorityPath -Password $password | Out-Null
    }

    $publicCert = Join-Path $ResultDir 'HotelDruid-sandbox.cer'
    Export-Certificate -Cert $authority -FilePath $publicCert | Out-Null
    Write-Step "Certificate file $publicCert"

    $root = New-Object System.Security.Cryptography.X509Certificates.X509Store('Root', 'CurrentUser')
    $root.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    try { $root.Add($authority) }
    finally { $root.Close() }

    $machineName = @($names | Where-Object { $_ -notmatch '^\d{1,3}(\.\d{1,3}){3}$' -and $_ -ne 'localhost' } | Select-Object -First 1)
    if ($machineName.Count -eq 0) { $machineName = @('HotelDruid') }
    $ordered = New-Object System.Collections.Generic.List[string]
    foreach ($value in @($machineName[0]) + @($names)) {
        if ($value -and -not $ordered.Contains($value)) { $ordered.Add($value) }
    }
    $san = @()
    foreach ($value in $ordered) {
        if ($value -match '^\d{1,3}(\.\d{1,3}){3}$') { $san += "IPAddress=$value" }
        else { $san += "DNS=$value" }
    }
    $deskCert = New-SelfSignedCertificate `
        -Type Custom `
        -Subject "CN=$($machineName[0])" `
        -Signer $authority `
        -CertStoreLocation 'Cert:\CurrentUser\My' `
        -KeyUsage DigitalSignature, KeyEncipherment `
        -TextExtension @("2.5.29.17={text}$($san -join '&')", '2.5.29.37={text}1.3.6.1.5.5.7.3.1') `
        -NotAfter (Get-Date).AddDays(2) `
        -FriendlyName 'HotelDruid sandbox desk'
    $pfx = Join-Path $ResultDir 'desk.pfx'
    Export-PfxCertificate -Cert $deskCert -FilePath $pfx -Password $password | Out-Null
    Write-Step "Certificate name: $($machineName[0])"

    netsh advfirewall firewall add rule name="HotelDruid phone" dir=in action=allow protocol=TCP localport=8080 | Out-Null

    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    $env:ASPNETCORE_URLS = 'https://0.0.0.0:8080'
    $env:ASPNETCORE_Kestrel__Certificates__Default__Path = $pfx
    $env:ASPNETCORE_Kestrel__Certificates__Default__Password = $passwordText
    $env:HOTELDRUID_DATAROOT = $data
    $env:HOTELDRUID_LOGDIR = $logs
    $env:Identity__Provider = 'none'
    $demoFile = Join-Path $ResultDir 'demo.txt'
    if (Test-Path $demoFile) {
        $demo = @(Get-Content -Path $demoFile)
        if ($demo.Count -ge 3) {
            $env:HOTELDRUID_SANDBOX_DEMO = 'true'
            $env:HOTELDRUID_SANDBOX_HOST = $demo[0].Trim()
            $env:HOTELDRUID_SANDBOX_PORT = $demo[1].Trim()
            $env:HOTELDRUID_SANDBOX_SCRIPT = $demo[2].Trim()
            if ($demo.Count -ge 4) { $env:HOTELDRUID_SANDBOX_DOWNLOADS = $demo[3].Trim() }
        }
    }
    Write-Step 'Starting HotelDruid.Api.exe for the phone'
    Start-Process -FilePath $exe -WorkingDirectory $dest

    $ok = $false
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Seconds 1
        try {
            $response = Invoke-WebRequest -Uri 'https://127.0.0.1:8080/health' -UseBasicParsing -TimeoutSec 2
            if ($response.StatusCode -eq 200) { $ok = $true; break }
        }
        catch { }
    }
    if (-not $ok) { throw 'The desk did not answer https://127.0.0.1:8080/health.' }

    Set-Content -Path (Join-Path $ResultDir 'result.txt') -Value 'ok' -Encoding UTF8
    Write-Step 'The desk is listening for the phone.'
}
catch {
    Write-Step $_.Exception.Message
    Set-Content -Path (Join-Path $ResultDir 'result.txt') -Value $_.Exception.Message -Encoding UTF8
    exit 1
}
