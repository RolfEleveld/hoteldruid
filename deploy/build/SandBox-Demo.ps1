<#
.SYNOPSIS
  Open a disposable hotel in Windows Sandbox and let a phone on this Wi-Fi use it.

.DESCRIPTION
  The installed hotel is not opened and its files are not used. Windows Sandbox
  has no address of its own on the Wi-Fi, so this script forwards one port on
  this PC into the sandbox. Closing the sandbox window removes the forward and
  the demo hotel.

  The sandbox starts the Windows package from package-selfcontained.ps1.
  The runtime is already in that folder, so nothing is installed. This script
  does not build or download a newer package. The person running the demo
  updates it with package-selfcontained.ps1 -Runtime win-x64.

  A phone on the same Wi-Fi opens the printed https address. The host name is
  detected on this computer. The sandbox creates the certificate for that name
  and the script leaves HotelDruid-sandbox.cer and SandBox-Demo.txt in
  artifacts\sandbox-demo under this solution. Install the certificate on
  the phone before opening the
  desk. Later sandboxes reuse the same certificate. The test script is
  SandBox-Demo.ps1.

.EXAMPLE
  pwsh -NoProfile -File .\deploy\build\SandBox-Demo.ps1
#>
param(
    [string]$AppDir = '',
    [int]$Port = 18080
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Test-IsAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-IsAdministrator)) {
    Write-Host 'Administrator approval is required to open the port for the phone.' -ForegroundColor Yellow
    $launch = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Port $Port"
    if (-not [string]::IsNullOrWhiteSpace($AppDir)) { $launch += " -AppDir `"$AppDir`"" }
    $elevated = Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -ArgumentList $launch -Verb RunAs -Wait -PassThru
    if ($elevated) { exit $elevated.ExitCode }
    exit 1
}

function Test-SandboxRunning {
    $names = @('WindowsSandbox', 'WindowsSandboxClient', 'WindowsSandboxServer', 'WindowsSandboxRemoteSession', 'vmmemWindowsSandbox')
    return @(Get-Process -Name $names -ErrorAction SilentlyContinue).Count -gt 0
}

function Get-DemoHostName {
    try {
        $detected = [System.Net.Dns]::GetHostName()
        if (-not [string]::IsNullOrWhiteSpace($detected)) { return $detected.Trim().TrimEnd('.') }
    }
    catch { }
    return [Environment]::MachineName
}

$root = Resolve-Path (Join-Path $PSScriptRoot '../..')
if ([string]::IsNullOrWhiteSpace($AppDir)) {
    $AppDir = Join-Path $root 'artifacts\selfcontained\win-x64'
}
if (-not (Test-Path (Join-Path $AppDir 'HotelDruid.Api.exe'))) {
    throw "The Windows package is missing. This demo uses the folder from package-selfcontained.ps1 and does not update it. Run package-selfcontained.ps1 -Runtime win-x64, then start the demo again."
}
$AppDir = (Resolve-Path $AppDir).Path
Write-Host 'This demo uses the Windows package from package-selfcontained.ps1.' -ForegroundColor Cyan
Write-Host "Package: $AppDir"
Write-Host 'This script does not update that package. Run package-selfcontained.ps1 -Runtime win-x64 when you want a newer one.'
$hostName = Get-DemoHostName
$scriptDir = Join-Path $PSScriptRoot 'selfcontained'
$bootstrap = Join-Path $scriptDir 'sandbox-phone.ps1'
$exe = Join-Path $AppDir 'HotelDruid.Api.exe'
if (-not (Test-Path $exe)) { throw "HotelDruid.Api.exe was not found in $AppDir. Run package-selfcontained.ps1 -Runtime win-x64, then start the demo again." }
if (-not (Test-Path $bootstrap)) { throw "sandbox-phone.ps1 was not found." }
if (-not (Test-Path "$env:SystemRoot\System32\WindowsSandbox.exe")) { throw 'Windows Sandbox is not installed on this computer.' }
if (Test-SandboxRunning) { throw 'A Windows Sandbox is already open. Close it, then run this script again.' }
if ($Port -lt 1 -or $Port -gt 65535) { throw "Port $Port is not valid." }

$resultDir = Join-Path ([System.IO.Path]::GetTempPath()) 'HotelDruid-phone-sandbox'
if (Test-Path $resultDir) { Remove-Item -Recurse -Force $resultDir }
New-Item -ItemType Directory -Path $resultDir | Out-Null
$authorityDir = Join-Path $env:LOCALAPPDATA 'HotelDruid\sandbox-ca'
$phoneAddresses = @(Get-NetIPAddress -AddressFamily IPv4 |
    Where-Object {
        $_.IPAddress -notlike '127.*' -and
        $_.IPAddress -notlike '169.254.*' -and
        $_.InterfaceAlias -notlike 'vEthernet*' -and
        $_.InterfaceAlias -notlike '*Loopback*'
    } |
    Select-Object -ExpandProperty IPAddress -Unique)
$addressLines = @($hostName)
$domain = [string][System.Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().DomainName
if ($domain -and $hostName -notlike "*.$domain") { $addressLines += "$hostName.$domain" }
$addressLines += @('localhost', '127.0.0.1') + $phoneAddresses
Set-Content -Path (Join-Path $resultDir 'addresses.txt') -Value $addressLines -Encoding ASCII
if (Test-Path (Join-Path $authorityDir 'authority.pfx')) {
    Copy-Item (Join-Path $authorityDir 'authority.pfx') (Join-Path $resultDir 'authority.pfx')
    Copy-Item (Join-Path $authorityDir 'password.txt') (Join-Path $resultDir 'password.txt')
}
$phoneFolder = Join-Path $root 'artifacts\sandbox-demo'
New-Item -ItemType Directory -Path $phoneFolder -Force | Out-Null
Write-Host "Certificate folder: $phoneFolder" -ForegroundColor Cyan
Set-Content -Path (Join-Path $resultDir 'demo.txt') -Value @($hostName, $Port, 'SandBox-Demo.ps1', $phoneFolder) -Encoding ASCII
if (-not (Test-Path (Join-Path $AppDir 'HotelDruid.Scenario.exe'))) {
    $scenarioCache = Join-Path $env:LOCALAPPDATA 'HotelDruid\scenario-win\HotelDruid.Scenario.exe'
    if (-not (Test-Path $scenarioCache)) {
        $scenarioProject = Join-Path $root 'tools\HotelDruid.Scenario\HotelDruid.Scenario.csproj'
        $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
        if ((Test-Path $scenarioProject) -and $dotnet) {
            Write-Host 'Preparing Hotel Belvedere once. The next sandbox start reuses it.' -ForegroundColor Cyan
            & dotnet publish $scenarioProject -c Release -r win-x64 --self-contained true -o (Split-Path $scenarioCache)
            if ($LASTEXITCODE -ne 0) { throw 'Preparing Hotel Belvedere failed.' }
        }
    }
    if (-not (Test-Path $scenarioCache)) { throw 'Hotel Belvedere is not in the Windows all-in-one, and it could not be prepared.' }
}
$scenarioFolder = ''
$scenarioCacheDir = Join-Path $env:LOCALAPPDATA 'HotelDruid\scenario-win'
if (-not (Test-Path (Join-Path $AppDir 'HotelDruid.Scenario.exe')) -and (Test-Path (Join-Path $scenarioCacheDir 'HotelDruid.Scenario.exe'))) {
    $scenarioFolder = @"
    <MappedFolder>
      <HostFolder>$scenarioCacheDir</HostFolder>
      <SandboxFolder>C:\HotelDruidScenario</SandboxFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
"@
}
$wsbPath = Join-Path $resultDir 'HotelDruid-phone.wsb'
$command = "C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -NoExit -NoProfile -ExecutionPolicy Bypass -File C:\HotelDruidScripts\sandbox-phone.ps1 -Source C:\HotelDruidApp -ResultDir C:\HotelDruidResult"
$wsb = @"
<Configuration>
  <Networking>Enable</Networking>
  <MappedFolders>
    <MappedFolder>
      <HostFolder>$AppDir</HostFolder>
      <SandboxFolder>C:\HotelDruidApp</SandboxFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
    <MappedFolder>
      <HostFolder>$scriptDir</HostFolder>
      <SandboxFolder>C:\HotelDruidScripts</SandboxFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
$scenarioFolder
    <MappedFolder>
      <HostFolder>$resultDir</HostFolder>
      <SandboxFolder>C:\HotelDruidResult</SandboxFolder>
      <ReadOnly>false</ReadOnly>
    </MappedFolder>
  </MappedFolders>
  <LogonCommand>
    <Command>$command</Command>
  </LogonCommand>
</Configuration>
"@
Set-Content -Path $wsbPath -Value $wsb -Encoding Unicode

$ruleName = 'HotelDruid phone sandbox'
$forwarded = $false
try {
    Write-Host 'Starting Windows Sandbox. The hotel inside it is new and is discarded when the window closes.' -ForegroundColor Cyan
    Start-Process -FilePath "$env:SystemRoot\System32\WindowsSandbox.exe" -ArgumentList "`"$wsbPath`""

    $ipFile = Join-Path $resultDir 'ip.txt'
    $deadline = (Get-Date).AddMinutes(10)
    while (-not (Test-Path $ipFile) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 2 }
    if (-not (Test-Path $ipFile)) { throw 'The sandbox did not publish an address. See setup.log in the result folder.' }
    $sandboxIp = (Get-Content -Path $ipFile -Raw).Trim()
    if ($sandboxIp -notmatch '^\d{1,3}(\.\d{1,3}){3}$') { throw "The sandbox address '$sandboxIp' is not usable." }

    Set-Service -Name iphlpsvc -StartupType Manual -ErrorAction SilentlyContinue
    Start-Service -Name iphlpsvc
    netsh interface portproxy delete v4tov4 listenaddress=0.0.0.0 listenport=$Port | Out-Null
    netsh interface portproxy add v4tov4 listenaddress=0.0.0.0 listenport=$Port connectaddress=$sandboxIp connectport=8080 | Out-Null
    $forwarded = $true
    $existing = Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue
    if ($existing) { Remove-NetFirewallRule -DisplayName $ruleName }
    New-NetFirewallRule -DisplayName $ruleName -Direction Inbound -Action Allow -Protocol TCP -LocalPort $Port | Out-Null

    $phones = @(Get-NetIPAddress -AddressFamily IPv4 |
        Where-Object {
            $_.IPAddress -notlike '127.*' -and
            $_.IPAddress -notlike '169.254.*' -and
            $_.InterfaceAlias -notlike 'vEthernet*' -and
            $_.InterfaceAlias -notlike '*Loopback*'
        } |
        Select-Object -ExpandProperty IPAddress -Unique)

    $cer = Join-Path $resultDir 'HotelDruid-sandbox.cer'
    $cerDeadline = (Get-Date).AddMinutes(8)
    while (-not (Test-Path $cer) -and (Get-Date) -lt $cerDeadline) { Start-Sleep -Seconds 1 }
    $desktopCer = Join-Path $phoneFolder 'HotelDruid-sandbox.cer'
    if (Test-Path $cer) { Copy-Item $cer $desktopCer -Force }

    $note = @(
        "Install HotelDruid-sandbox.cer from $phoneFolder on the phone before opening the desk.",
        'The test script is SandBox-Demo.ps1.',
        'The Windows package comes from package-selfcontained.ps1. Update that package yourself before the demo.',
        "Open https://${hostName}:$Port/"
    )
    if (Test-Path $desktopCer) {
        Set-Content -Path (Join-Path (Split-Path $desktopCer) 'SandBox-Demo.txt') -Value $note -Encoding UTF8
    }
    Write-Host ''
    Write-Host $note[0] -ForegroundColor Yellow
    Write-Host $note[1]
    Write-Host $note[2]
    Write-Host "The phone must be on this Wi-Fi. The host name was detected as $hostName." -ForegroundColor Green
    Write-Host $note[3]
    if ($domain -and $hostName -notlike "*.$domain") { Write-Host "https://${hostName}.${domain}:$Port/" }
    foreach ($phone in $phones) { Write-Host "https://${phone}:$Port/" }
    if (Test-Path $desktopCer) { Write-Host "Certificate: $desktopCer" -ForegroundColor Green }
    Write-Host 'On an iPhone, turn on full trust after the certificate is installed. The same file works for the next sandbox.' -ForegroundColor Green
    Write-Host 'The installed hotel on this PC is not used.'
    Write-Host 'Close the sandbox window to end the demo.'
    Write-Host ''

    $appeared = (Get-Date).AddSeconds(30)
    while (-not (Test-SandboxRunning) -and (Get-Date) -lt $appeared) { Start-Sleep -Seconds 1 }
    if (Test-SandboxRunning) {
        while (Test-SandboxRunning) { Start-Sleep -Seconds 3 }
        Write-Host 'The sandbox is closed.' -ForegroundColor Cyan
    }
    else {
        Write-Host 'Press Enter to close the phone port.'
        [void](Read-Host)
    }
}
finally {
    $kept = Join-Path $env:LOCALAPPDATA 'HotelDruid\sandbox-ca'
    $made = Join-Path $resultDir 'authority.pfx'
    if (Test-Path $made) {
        New-Item -ItemType Directory -Path $kept -Force | Out-Null
        Copy-Item $made (Join-Path $kept 'authority.pfx') -Force
        Copy-Item (Join-Path $resultDir 'password.txt') (Join-Path $kept 'password.txt') -Force
    }
    if ($forwarded) {
        netsh interface portproxy delete v4tov4 listenaddress=0.0.0.0 listenport=$Port | Out-Null
    }
    $existing = Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue
    if ($existing) { Remove-NetFirewallRule -DisplayName $ruleName }
    if (Test-Path $resultDir) { Remove-Item -Recurse -Force $resultDir -ErrorAction SilentlyContinue }
}
