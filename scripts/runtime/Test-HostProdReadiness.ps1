#Requires -Version 5.1
<#
.SYNOPSIS
    Comprehensive production readiness check for a NextGPU host machine.

.DESCRIPTION
    Non-destructive check of identity, core services, Sunshine/Moonlight pairing,
    drivers (VDD/VAD/Client Mic), scheduled tasks, rental accounts, apps.json, and wallpaper.
    Outputs [OK] / [WARN] / [FAIL] lines compatible with NextGPU.App verification dialog.
    Exit code 0 = ready for prod (no FAILs); exit code 1 = one or more FAILs.
#>
[CmdletBinding()]
param(
    [string]$RepoRoot = ''
)

$ErrorActionPreference = 'SilentlyContinue'

if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
    $RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
}

$script:OkCount = 0
$script:WarnCount = 0
$script:FailCount = 0

function Write-Section([string]$Title) {
    Write-Host ''
    Write-Host ("=== $Title ===") -ForegroundColor Cyan
}

function Write-Check {
    param(
        [ValidateSet('OK', 'WARN', 'FAIL', 'INFO')]
        [string]$Status,
        [string]$Message
    )
    switch ($Status) {
        'OK'   { $script:OkCount++;   $color = 'Green' }
        'WARN' { $script:WarnCount++; $color = 'Yellow' }
        'FAIL' { $script:FailCount++; $color = 'Red' }
        'INFO' { $color = 'Gray' }
    }
    Write-Host ("[{0}] {1}" -f $Status, $Message) -ForegroundColor $color
}

Write-Host 'NextGPU Production Readiness Verification' -ForegroundColor White
Write-Host ("Host: {0}  User: {1}  Time: {2}" -f $env:COMPUTERNAME, $env:USERNAME, (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
Write-Host ("Repo: {0}" -f $RepoRoot)

# ==================================================
# 1. Machine Identity & Status
# ==================================================
Write-Section '1. Machine Identity & Status'

$domainFile = Join-Path $RepoRoot 'domain.txt'
if (Test-Path -LiteralPath $domainFile) {
    $kv = @{}
    foreach ($line in (Get-Content -LiteralPath $domainFile)) {
        if ($line -match '^\s*([^#=]+?)=(.*)$') {
            $kv[$matches[1].Trim()] = $matches[2].Trim()
        }
    }
    $comp = $kv['COMPUTER_NAME']
    $pubIp = $kv['PUBLIC_IP']
    $dom = $kv['DOMAIN']
    if ($comp -and $pubIp) {
        Write-Check 'OK' "domain.txt valid (COMPUTER_NAME=$comp, PUBLIC_IP=$pubIp, DOMAIN=$dom)"
    } else {
        Write-Check 'FAIL' "domain.txt missing COMPUTER_NAME or PUBLIC_IP ($domainFile)"
    }
} else {
    Write-Check 'FAIL' "domain.txt not found at $domainFile"
}

$repoMarker = Join-Path $env:ProgramData 'nextGPU\repo-root.txt'
if (Test-Path -LiteralPath $repoMarker) {
    $markedRoot = (Get-Content -LiteralPath $repoMarker -Raw).Trim()
    if ($markedRoot -and (Test-Path -LiteralPath $markedRoot)) {
        Write-Check 'OK' "repo-root.txt points to $markedRoot"
    } else {
        Write-Check 'FAIL' "repo-root.txt points to missing path: $markedRoot"
    }
} else {
    Write-Check 'WARN' "repo-root.txt missing ($repoMarker)"
}

$statusFlag = Join-Path $env:ProgramData 'nextGPU\machine-status.flag'
if (Test-Path -LiteralPath $statusFlag) {
    $st = (Get-Content -LiteralPath $statusFlag -Raw).Trim()
    if ($st -ieq 'online') {
        Write-Check 'OK' "machine-status.flag = online"
    } elseif ($st -ieq 'updating') {
        Write-Check 'WARN' "machine-status.flag = updating (update in progress)"
    } else {
        Write-Check 'FAIL' "machine-status.flag = $st (expected online)"
    }
} else {
    Write-Check 'WARN' "machine-status.flag not found (defaults to online)"
}

# ==================================================
# 2. Core Services & Local HTTP
# ==================================================
Write-Section '2. Core Services & Local HTTP'

foreach ($svcName in @('cloudflared', 'moonlight-web', 'NextGPUService')) {
    $svc = Get-Service -Name $svcName -ErrorAction SilentlyContinue
    if ($null -eq $svc) {
        Write-Check 'FAIL' "Service '$svcName' is not installed"
    } elseif ($svc.Status -eq 'Running') {
        Write-Check 'OK' "Service '$svcName' is Running"
    } else {
        Write-Check 'FAIL' "Service '$svcName' is $($svc.Status) (expected Running)"
    }
}

$sunshineExe = 'C:\Program Files\Sunshine\sunshine.exe'
if (Test-Path -LiteralPath $sunshineExe) {
    $sunProc = Get-Process -Name 'sunshine' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($sunProc) {
        Write-Check 'OK' "Sunshine installed and running (PID $($sunProc.Id))"
    } else {
        Write-Check 'FAIL' "Sunshine installed but sunshine.exe is NOT running"
    }
} else {
    Write-Check 'FAIL' "Sunshine not found at $sunshineExe"
}

try {
    $resp = Invoke-WebRequest -Uri 'http://127.0.0.1:8080' -UseBasicParsing -TimeoutSec 5
    if ($resp.StatusCode -eq 200) {
        Write-Check 'OK' "Moonlight web http://127.0.0.1:8080 returned HTTP 200"
    } else {
        Write-Check 'FAIL' "Moonlight web http://127.0.0.1:8080 returned HTTP $($resp.StatusCode)"
    }
} catch {
    Write-Check 'FAIL' "Moonlight web http://127.0.0.1:8080 unreachable: $($_.Exception.Message)"
}

# ==================================================
# 3. Streaming Credentials & Pairing
# ==================================================
Write-Section '3. Streaming Credentials & Pairing'

$credTest = Join-Path $RepoRoot 'scripts\provisioning\Test-StreamingCredentials.ps1'
if (Test-Path -LiteralPath $credTest) {
    & powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $credTest -RepoRoot $RepoRoot | Out-Null
    switch ($LASTEXITCODE) {
        0 { Write-Check 'OK' 'Sunshine API credentials and Moonlight pairing material OK' }
        1 { Write-Check 'FAIL' 'Moonlight pairing material missing or incomplete' }
        2 { Write-Check 'FAIL' 'Sunshine API credentials missing or empty' }
        3 { Write-Check 'FAIL' 'Both Sunshine credentials and Moonlight pairing material missing' }
        default { Write-Check 'WARN' "Test-StreamingCredentials.ps1 exited with code $LASTEXITCODE" }
    }
} else {
    Write-Check 'WARN' "Test-StreamingCredentials.ps1 not found at $credTest"
}

# ==================================================
# 4. Drivers (VDD, VAD, Client Mic)
# ==================================================
Write-Section '4. Drivers (VDD, VAD, Client Mic)'

$vdd = Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -like 'DISPLAY\MTT1337*' -and $_.Status -eq 'OK' } | Select-Object -First 1
if ($vdd) {
    Write-Check 'OK' "VDD virtual display OK ($($vdd.InstanceId))"
} else {
    Write-Check 'FAIL' 'VDD virtual display (DISPLAY\MTT1337*) not found or not OK'
}

$sunshineConf = 'C:\Program Files\Sunshine\config\sunshine.conf'
if (Test-Path -LiteralPath $sunshineConf) {
    $outputNameLine = Get-Content -LiteralPath $sunshineConf -ErrorAction SilentlyContinue |
        Where-Object { $_ -match '^\s*output_name\s*=\s*(.+?)(?:\s+#.*)?$' } |
        Select-Object -First 1
    if ($outputNameLine -and $outputNameLine -match '^\s*output_name\s*=\s*(.+?)(?:\s+#.*)?$') {
        $outputNameVal = $matches[1].Trim()
        if (-not [string]::IsNullOrWhiteSpace($outputNameVal)) {
            Write-Check 'OK' "Sunshine VDD output_name bound in sunshine.conf ($outputNameVal)"
        } else {
            Write-Check 'FAIL' 'Sunshine output_name is empty in sunshine.conf (registered without VDD — run Set-SunshineVddOutput.ps1)'
        }
    } else {
        Write-Check 'FAIL' 'Sunshine output_name is missing in sunshine.conf (registered without VDD — run Set-SunshineVddOutput.ps1)'
    }
} else {
    Write-Check 'FAIL' "sunshine.conf not found at $sunshineConf"
}

$vad = Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object {
    ($_.InstanceId -like 'ROOT\VirtualAudioDriver*' -or $_.FriendlyName -like '*VB-Audio Virtual Cable*') -and $_.Status -eq 'OK'
} | Select-Object -First 1
if ($vad) {
    Write-Check 'OK' "VAD virtual audio OK ($($vad.FriendlyName))"
} else {
    Write-Check 'FAIL' 'VAD virtual audio (VirtualAudioDriver / VB-CABLE) not found or not OK'
}

$micFound = $false
$micActive = $false
$micName = ''
$capRoot = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture'
if (Test-Path -LiteralPath $capRoot) {
    foreach ($item in (Get-ChildItem -LiteralPath $capRoot -ErrorAction SilentlyContinue)) {
        $st = [int](Get-ItemProperty -LiteralPath $item.PSPath -Name DeviceState -ErrorAction SilentlyContinue).DeviceState
        if (($st -band 2) -ne 0) { continue }
        $gp = Get-ItemProperty -LiteralPath (Join-Path $item.PSPath 'Properties') -ErrorAction SilentlyContinue
        $fn = [string]$gp.'{a45c254e-df1c-4efd-8020-67d146a850e0},14'
        $dd = [string]$gp.'{a45c254e-df1c-4efd-8020-67d146a850e0},2'
        if (($fn + ' ' + $dd) -like '*Steam Streaming Microphone*') {
            $micFound = $true
            $micName = if ($fn) { $fn } else { $dd }
            if (($st -band 1) -ne 0) { $micActive = $true }
        }
    }
}
if ($micFound -and ($micActive -or $env:SESSIONNAME -like 'RDP-*')) {
    Write-Check 'OK' "Client Mic ready ($micName)"
} elseif ($micFound) {
    Write-Check 'WARN' "Steam Streaming Microphone present but not ACTIVE ($micName)"
} else {
    Write-Check 'WARN' 'Steam Streaming Microphone not installed (renter voice uplink unavailable)'
}

# ==================================================
# 5. Sunshine Scripts & Scheduled Tasks
# ==================================================
Write-Section '5. Sunshine Scripts & Scheduled Tasks'

$sunScriptsDir = 'C:\Program Files\Sunshine\scripts'
$requiredScripts = @('startSession.ps1', 'endSession.ps1', 'cancelSession.ps1', 'eventLogs.ps1', 'launchGame.ps1')
$missingScripts = @()
foreach ($s in $requiredScripts) {
    if (-not (Test-Path -LiteralPath (Join-Path $sunScriptsDir $s))) {
        $missingScripts += $s
    }
}
if ($missingScripts.Count -eq 0) {
    Write-Check 'OK' "All required Sunshine scripts present in $sunScriptsDir"
} else {
    Write-Check 'FAIL' ("Missing Sunshine script(s) in {0}: {1}" -f $sunScriptsDir, ($missingScripts -join ', '))
}

foreach ($taskName in @('EndSession', 'nextGPU-AutoRepair', 'nextGPU-Heartbeat')) {
    $t = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    if ($null -eq $t) {
        Write-Check 'FAIL' "Scheduled task '$taskName' is missing"
    } elseif ($t.State -eq 'Disabled') {
        Write-Check 'FAIL' "Scheduled task '$taskName' is Disabled"
    } else {
        Write-Check 'OK' "Scheduled task '$taskName' is $($t.State)"
    }
}

if ([System.Diagnostics.EventLog]::SourceExists('LogoffManager')) {
    Write-Check 'OK' "EventLog source 'LogoffManager' is registered"
} else {
    Write-Check 'FAIL' "EventLog source 'LogoffManager' is NOT registered (EndSession Event 2002 will fail)"
}

# ==================================================
# 6. Rental Accounts & Security
# ==================================================
Write-Section '6. Rental Accounts & Security'

foreach ($acct in @('nextGPU', 'NextGPU-Admin', 'nextGPU-steam')) {
    $u = Get-LocalUser -Name $acct -ErrorAction SilentlyContinue
    if ($u) {
        Write-Check 'OK' "Local user '$acct' exists (Enabled=$($u.Enabled))"
    } else {
        Write-Check 'FAIL' "Local user '$acct' is missing"
    }
}

$adminCred = Join-Path $env:ProgramData 'nextGPU\admincred.dat'
if (Test-Path -LiteralPath $adminCred) {
    Write-Check 'OK' "admincred.dat present ($adminCred)"
} else {
    Write-Check 'WARN' "admincred.dat missing ($adminCred)"
}

# ==================================================
# 7. Sunshine Apps & Wallpaper
# ==================================================
Write-Section '7. Sunshine Apps & Wallpaper'

$appsJson = 'C:\Program Files\Sunshine\config\apps.json'
if (Test-Path -LiteralPath $appsJson) {
    try {
        $parsed = Get-Content -LiteralPath $appsJson -Raw | ConvertFrom-Json
        $appCount = @($parsed.apps).Count
        if ($appCount -gt 0) {
            Write-Check 'OK' "Sunshine apps.json valid ($appCount app(s) configured)"
        } else {
            Write-Check 'WARN' 'Sunshine apps.json has 0 apps configured'
        }
    } catch {
        Write-Check 'FAIL' "Sunshine apps.json is invalid JSON: $($_.Exception.Message)"
    }
} else {
    Write-Check 'FAIL' "Sunshine apps.json not found at $appsJson"
}

$wpDir = 'C:\Users\Public\Wallpaper'
if (Test-Path -LiteralPath $wpDir) {
    $wpFiles = @(Get-ChildItem -LiteralPath $wpDir -File -ErrorAction SilentlyContinue)
    if ($wpFiles.Count -gt 0) {
        Write-Check 'OK' "Wallpaper directory has $($wpFiles.Count) file(s) ($wpDir)"
    } else {
        Write-Check 'WARN' "Wallpaper directory is empty ($wpDir)"
    }
} else {
    Write-Check 'WARN' "Wallpaper directory not found ($wpDir)"
}

# ==================================================
# Summary
# ==================================================
Write-Section 'Summary'
if ($script:FailCount -eq 0) {
    Write-Host ("READY FOR PROD ({0} OK, {1} Warn, 0 Fail)" -f $script:OkCount, $script:WarnCount) -ForegroundColor Green
    exit 0
} else {
    Write-Host ("NOT READY FOR PROD ({0} OK, {1} Warn, {2} Fail)" -f $script:OkCount, $script:WarnCount, $script:FailCount) -ForegroundColor Red
    exit 1
}
