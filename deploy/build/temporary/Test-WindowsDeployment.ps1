# Temporary Windows deployment test for pull requests. Remove after it passes cleanly.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$root = Resolve-Path (Join-Path $PSScriptRoot '../../..')
$work = Join-Path $env:RUNNER_TEMP 'hoteldruid-windows-deploy'
$installData = Join-Path $work 'data'
$serve = Join-Path $work 'serve'
$managerRoot = Join-Path $env:ProgramData 'HotelDruid'
$httpsPort = 5001
$httpPort = 5000
$baseBuild = 410
$nextBuild = 411
$failBuild = 412
$failed = $false
$server = $null

function Write-Step([string]$Message) {
    Write-Host ""
    Write-Host "== $Message" -ForegroundColor Cyan
}

function Fail([string]$Message) {
    throw $Message
}

function Get-Json([string]$Url) {
    return Invoke-RestMethod -Uri $Url -SkipCertificateCheck
}

function Wait-Status([string]$Url, [string]$ExpectedLabel, [int]$Seconds = 60) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    $last = $null
    while ((Get-Date) -lt $deadline) {
        try {
            $status = Get-Json $Url
            $last = [string]$status.buildNumber
            if (-not $last) { $last = [string]$status.BuildNumber }
            if ($last -eq $ExpectedLabel) { return $status }
        } catch {
            $last = $_.Exception.Message
        }
        Start-Sleep -Seconds 2
    }
    Fail "Timed out waiting for $Url to report $ExpectedLabel. Last value: $last"
}

function Read-Manager {
    $path = Join-Path $managerRoot 'manager\manager.json'
    return Get-Content $path -Raw | ConvertFrom-Json
}

function Write-Manager($Document) {
    $path = Join-Path $managerRoot 'manager\manager.json'
    $Document | ConvertTo-Json -Depth 8 | Set-Content -Path $path -Encoding UTF8
}

function Invoke-Manager([string]$Arguments) {
    $exe = Join-Path $managerRoot 'manager\HotelDruid.Manager.exe'
    $dll = Join-Path $managerRoot 'manager\HotelDruid.Manager.dll'
    if (Test-Path $exe) {
        & $exe --root $managerRoot @($Arguments.Split(' '))
    } elseif (Test-Path $dll) {
        & dotnet $dll --root $managerRoot @($Arguments.Split(' '))
    } else {
        Fail "The Manager was not installed under $managerRoot\manager."
    }
    if ($LASTEXITCODE -ne 0) { Fail "Manager $Arguments failed with exit $LASTEXITCODE." }
}

function Show-FailureLogs {
    Write-Host "---- scheduled tasks ----"
    foreach ($name in @('HotelDruid', 'HotelDruid Manager')) {
        $task = Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue
        if ($task) {
            $task | Format-List * | Out-String | Write-Host
            Get-ScheduledTaskInfo -TaskName $name | Format-List * | Out-String | Write-Host
            Export-ScheduledTask -TaskName $name | Write-Host
        } else {
            Write-Host "Task $name is missing."
        }
    }
    $backup = Get-ScheduledTask -TaskName 'HotelDruid Backup' -ErrorAction SilentlyContinue
    if ($backup) {
        $backup | Format-List * | Out-String | Write-Host
    } else {
        Write-Host "HotelDruid Backup is optional and was not registered."
    }
    Write-Host "---- logs ----"
    $logs = Join-Path $managerRoot 'logs'
    if (Test-Path $logs) {
        Get-ChildItem $logs -File -ErrorAction SilentlyContinue | ForEach-Object {
            Write-Host "FILE $($_.FullName)"
            Get-Content $_.FullName -Tail 80 -ErrorAction SilentlyContinue
        }
    }
    $managerJson = Join-Path $managerRoot 'manager\manager.json'
    if (Test-Path $managerJson) {
        Write-Host "---- manager.json ----"
        Get-Content $managerJson
    }
}

function Clear-HotelDruid {
    foreach ($name in @('HotelDruid', 'HotelDruid Manager', 'HotelDruid Backup')) {
        Unregister-ScheduledTask -TaskName $name -Confirm:$false -ErrorAction SilentlyContinue
    }
    Get-Process -Name 'HotelDruid.Api' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Get-NetTCPConnection -LocalPort $httpPort, $httpsPort, 5010, 5011 -ErrorAction SilentlyContinue |
        ForEach-Object { Stop-Process -Id $_.OwningProcess -Force -ErrorAction SilentlyContinue }
    if (Test-Path $managerRoot) {
        Remove-Item -Recurse -Force $managerRoot -ErrorAction SilentlyContinue
    }
}

function Publish-Build([int]$Build, [string]$Destination) {
    $env:HOTELDRUID_BUILD_NUMBER = [string]$Build
    & (Join-Path $root 'deploy\build\package-selfcontained.ps1') -Runtime 'win-x64' | Out-Host
    if ($LASTEXITCODE -ne 0) { Fail "Self-contained publish failed for build $Build." }
    $zip = Join-Path $root 'artifacts\HotelDruid-selfcontained-win-x64.zip'
    if (-not (Test-Path $zip)) { Fail "The Windows self-contained zip was not written." }
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    $target = Join-Path $Destination "HotelDruid-selfcontained-win-x64-$Build.zip"
    Copy-Item $zip $target -Force
    Write-Output -NoEnumerate ([string]$target)
}

try {
    New-Item -ItemType Directory -Path $work, $installData, $serve -Force | Out-Null
    Clear-HotelDruid

    Write-Step "Build the desktop installer package and the first Windows self-contained copy"
    $env:HOTELDRUID_BUILD_NUMBER = [string]$baseBuild
    & (Join-Path $root 'deploy\build\package-desktop.ps1') | Out-Host
    if ($LASTEXITCODE -ne 0) { Fail 'Desktop package build failed.' }
    $desktopZip = Join-Path $root 'artifacts\HotelDruid-desktop.zip'
    if (-not (Test-Path $desktopZip)) { Fail 'HotelDruid-desktop.zip was not written.' }
    $firstZip = Publish-Build -Build $baseBuild -Destination $serve

    Write-Step "Install with the Windows installer"
    $stage = Join-Path $work 'desktop'
    Expand-Archive -Path $desktopZip -DestinationPath $stage -Force
    $installer = Join-Path $stage 'HotelDruid.ps1'
    if (-not (Test-Path $installer)) { Fail 'The desktop package does not contain HotelDruid.ps1.' }
    & pwsh -NoProfile -ExecutionPolicy Bypass -File $installer -Action Install -NoBrowser -HttpPort $httpPort -HttpsPort $httpsPort -DataRoot $installData
    if ($LASTEXITCODE -ne 0) { Fail "Windows install failed with exit $LASTEXITCODE." }

    $health = Get-Json "https://localhost:$httpsPort/health"
    if (-not $health) { Fail 'HTTPS /health did not answer.' }
    $label = "4.10.9.$baseBuild"
    $status = Wait-Status "https://localhost:$httpsPort/api/status" $label
    Write-Host "Installed status: $($status | ConvertTo-Json -Compress)"

    Write-Step "Confirm the desk startup task and the Manager task"
    $deskTask = Get-ScheduledTask -TaskName 'HotelDruid' -ErrorAction SilentlyContinue
    if (-not $deskTask) { Fail 'The HotelDruid startup task is missing.' }
    $deskUser = [string]$deskTask.Principal.UserId
    if ($deskUser -notmatch 'LOCAL SERVICE|Local Service|S-1-5-19') {
        Fail "The desk startup task runs as $deskUser, not Local Service."
    }
    $managerTask = Get-ScheduledTask -TaskName 'HotelDruid Manager' -ErrorAction SilentlyContinue
    if (-not $managerTask) { Fail 'The HotelDruid Manager scheduled task is missing.' }
    Write-Host "Desk task user: $deskUser"
    Write-Host "Manager task user: $($managerTask.Principal.UserId) logon $($managerTask.Principal.LogonType)"

    Write-Step "Serve a newer build and switch"
    $secondZip = Publish-Build -Build $nextBuild -Destination $serve
    $versionPath = Join-Path $serve 'version.json'
    & (Join-Path $root 'deploy\build\write-version-json.ps1') -OutFile $versionPath -Build $nextBuild -Commit 'temporary-windows' -WinZip ([string]$secondZip) | Out-Host
    $python = Get-Command python -ErrorAction SilentlyContinue
    if (-not $python) { $python = Get-Command python3 -ErrorAction SilentlyContinue }
    if (-not $python) { Fail 'Python is required to serve version.json.' }
    $server = Start-Process -FilePath $python.Source -ArgumentList @('-m', 'http.server', '18080') -WorkingDirectory $serve -PassThru -WindowStyle Hidden
    Start-Sleep -Seconds 2

    $document = Read-Manager
    $document | Add-Member -NotePropertyName versionUrl -NotePropertyValue 'http://127.0.0.1:18080/version.json' -Force
    $document | Add-Member -NotePropertyName packageBaseUrl -NotePropertyValue 'http://127.0.0.1:18080' -Force
    Write-Manager $document

    Invoke-Manager 'check'
    $document = Read-Manager
    if ([string]$document.houses[0].state -ne 'staged') {
        Fail "The newer build was not staged. State is $($document.houses[0].state). Error: $($document.houses[0].lastError) $($document.lastCheckError)"
    }
    Invoke-Manager 'switch'
    $nextLabel = "4.10.9.$nextBuild"
    Wait-Status "https://localhost:$httpsPort/api/status" $nextLabel | Out-Null
    $document = Read-Manager
    if ([string]$document.houses[0].installedLabel -ne $nextLabel) {
        Fail "After switch the installed label is $($document.houses[0].installedLabel)."
    }

    Write-Step "Clear the recorded PID and roll back through the netstat fallback"
    $document.houses[0].publicPid = $null
    Write-Manager $document
    Invoke-Manager 'rollback-all'
    Wait-Status "https://localhost:$httpsPort/api/status" $label | Out-Null
    $listeners = @(Get-NetTCPConnection -LocalPort $httpsPort -State Listen -ErrorAction SilentlyContinue)
    if ($listeners.Count -lt 1) { Fail 'After the netstat fallback stop and rollback, HTTPS is not listening.' }

    Write-Step "Switch forward again, then force a smoke failure"
    Invoke-Manager 'check'
    Invoke-Manager 'switch'
    Wait-Status "https://localhost:$httpsPort/api/status" $nextLabel | Out-Null

    $failZip = Publish-Build -Build $failBuild -Destination $serve
    & (Join-Path $root 'deploy\build\write-version-json.ps1') -OutFile $versionPath -Build $failBuild -Commit 'temporary-windows-fail' -WinZip ([string]$failZip) | Out-Host
    Invoke-Manager 'check'
    $document = Read-Manager
    $document.houses[0].forceSmokeFailure = $true
    Write-Manager $document
    Invoke-Manager 'switch desk'
    Wait-Status "https://localhost:$httpsPort/api/status" $nextLabel | Out-Null
    $document = Read-Manager
    $reason = [string]$document.houses[0].lastError
    if ($reason -notmatch '503|/health') {
        Fail "Rollback did not keep the failure reason. lastError was '$reason'."
    }
    Write-Host "Kept failure reason: $reason"

    Write-Step "Add a second house and switch all"
    $secondData = Join-Path $work 'house-two'
    New-Item -ItemType Directory -Path $secondData -Force | Out-Null
    $document = Read-Manager
    $document.houses[0].forceSmokeFailure = $false
    $houses = @($document.houses)
    $houses += [pscustomobject]@{
        name = 'beta'
        httpPort = 5010
        httpsPort = 5011
        dataFolder = $secondData
        installedLabel = $nextLabel
        installedBuild = $nextBuild
        state = 'idle'
    }
    $document.houses = $houses
    Write-Manager $document
    Invoke-Manager 'start-house beta'
    Wait-Status 'https://localhost:5011/api/status' $nextLabel | Out-Null
    & (Join-Path $root 'deploy\build\write-version-json.ps1') -OutFile $versionPath -Build $failBuild -Commit 'temporary-windows-all' -WinZip ([string]$failZip) | Out-Host
    Invoke-Manager 'check'
    Invoke-Manager 'switch'
    $failLabel = "4.10.9.$failBuild"
    Wait-Status "https://localhost:$httpsPort/api/status" $failLabel | Out-Null
    Wait-Status 'https://localhost:5011/api/status' $failLabel | Out-Null

    Write-Host "Windows deployment test passed."
}
catch {
    $failed = $true
    Write-Host $_ -ForegroundColor Red
    Show-FailureLogs
    throw
}
finally {
    if ($server -and -not $server.HasExited) { Stop-Process -Id $server.Id -Force -ErrorAction SilentlyContinue }
    Clear-HotelDruid
    if ($failed) { exit 1 }
}
