#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Arm / remove / run the Security break-glass task as NT AUTHORITY\SYSTEM (always-on while registered).

.DESCRIPTION
  Registers nextGPU-SecurityRollbackBoot to run as SYSTEM (not any interactive user):
    - At every startup, after DelayMinutes (default 5)
    - And every RepeatMinutes (default 30) while the task stays registered
    - Restart on failure; StartWhenAvailable; no battery/idle skip; Enabled

  -Action RunNow starts the task as SYSTEM immediately.
  Unregister when harden is stable — until then rollback keeps applying on the schedule.
#>
param(
    [ValidateSet('Register', 'Unregister', 'Status', 'RunNow')]
    [string]$Action = 'Register',
    [int]$DelayMinutes = 5,
    [int]$RepeatMinutes = 30
)

$ErrorActionPreference = 'Stop'
$taskName = 'nextGPU-SecurityRollbackBoot'
$deployDir = Join-Path $env:ProgramData 'nextGPU\security-rollback'
$logDir = Join-Path $env:ProgramData 'nextGPU\logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null

function Get-RepoRoot {
    if ($env:NEXTGPU_REPO_ROOT) { return $env:NEXTGPU_REPO_ROOT.TrimEnd('\') }
    $marker = Join-Path $env:ProgramData 'nextGPU\repo-root.txt'
    if (Test-Path -LiteralPath $marker) {
        $r = (Get-Content -LiteralPath $marker -Raw).Trim().TrimEnd('\')
        if ($r -and (Test-Path -LiteralPath $r)) { return $r }
    }
    return (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
}

function Publish-RollbackBundle {
    param([string]$RepoRoot)
    New-Item -ItemType Directory -Force -Path $deployDir | Out-Null
    $files = @(
        @{ Src = 'scripts\runtime\Invoke-NextGpuSecurityRollback.ps1'; Dst = 'Invoke-NextGpuSecurityRollback.ps1' }
        @{ Src = 'scripts\runtime\Set-NextGpuDenyInteractiveLogon.ps1'; Dst = 'Set-NextGpuDenyInteractiveLogon.ps1' }
        @{ Src = 'scripts\appcontrol\Clear-NextGpuAppControl.ps1'; Dst = 'Clear-NextGpuAppControl.ps1' }
        @{ Src = 'scripts\appcontrol\AppLocker-Common.ps1'; Dst = 'AppLocker-Common.ps1' }
        @{ Src = 'scripts\appcontrol\Enable-NextGpuConstrainedLanguage.ps1'; Dst = 'Enable-NextGpuConstrainedLanguage.ps1' }
    )
    foreach ($f in $files) {
        $from = Join-Path $RepoRoot $f.Src
        $to = Join-Path $deployDir $f.Dst
        if (-not (Test-Path -LiteralPath $from)) {
            Write-Warning "Missing source (skipped): $from"
            continue
        }
        Copy-Item -LiteralPath $from -Destination $to -Force
        Write-Host "[*] Deployed $($f.Dst)"
    }
    $rollback = Join-Path $deployDir 'Invoke-NextGpuSecurityRollback.ps1'
    if (-not (Test-Path -LiteralPath $rollback)) {
        throw "Rollback script missing after deploy: $rollback"
    }
    try {
        $acl = Get-Acl -LiteralPath $deployDir
        $acl.SetAccessRuleProtection($true, $false)
        foreach ($sid in @('S-1-5-18', 'S-1-5-32-544')) {
            $id = New-Object System.Security.Principal.SecurityIdentifier($sid)
            $rule = New-Object System.Security.AccessControl.FileSystemAccessRule(
                $id, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')
            $acl.AddAccessRule($rule)
        }
        Set-Acl -LiteralPath $deployDir -AclObject $acl
    }
    catch {
        Write-Warning "Deploy ACL: $($_.Exception.Message)"
    }
    return $rollback
}

function Assert-TaskRunsAsSystem {
    param($Task)
    $userId = $null
    try { $userId = $Task.Principal.UserId } catch { }
    $ok = $userId -and (
        $userId -eq 'SYSTEM' -or
        $userId -eq 'NT AUTHORITY\SYSTEM' -or
        $userId -like '*\SYSTEM' -or
        $userId -eq 'S-1-5-18'
    )
    if (-not $ok) {
        throw "Task principal must be NT AUTHORITY\SYSTEM (got '$userId'). Refusing unsafe registration."
    }
}

function Enable-RollbackTaskHard {
    param([string]$Name)
    try { Enable-ScheduledTask -TaskName $Name -ErrorAction Stop | Out-Null } catch { }
    # schtasks enable is belt-and-suspenders on some builds
    & schtasks.exe /Change /TN $Name /ENABLE 2>$null | Out-Null
}

if ($Action -eq 'Status') {
    $t = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    if (-not $t) {
        Write-Host "Task '$taskName': NOT REGISTERED"
        exit 0
    }
    $info = Get-ScheduledTaskInfo -TaskName $taskName
    Write-Host "Task '$taskName': State=$($t.State)"
    Write-Host "RunAs: $($t.Principal.UserId)  LogonType=$($t.Principal.LogonType)  RunLevel=$($t.Principal.RunLevel)"
    Write-Host "LastResult=$($info.LastTaskResult) LastRun=$($info.LastRunTime) NextRun=$($info.NextRunTime)"
    Write-Host "Triggers: $(($t.Triggers | ForEach-Object { $_.CimClass.CimClassName }) -join ', ')"
    Write-Host "Settings: StartWhenAvailable=$($t.Settings.StartWhenAvailable) AllowStartIfOnBatteries=$($t.Settings.AllowStartIfOnBatteries) RestartCount=$($t.Settings.RestartCount)"
    Write-Host "Deploy dir: $deployDir"
    try { Assert-TaskRunsAsSystem -Task $t; Write-Host 'Principal check: SYSTEM OK' }
    catch { Write-Host "Principal check: $($_.Exception.Message)" }
    if ($t.State -eq 'Disabled') {
        Write-Host '[!] Task is Disabled — re-run Register or Enable-ScheduledTask'
    }
    exit 0
}

if ($Action -eq 'Unregister') {
    $existing = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    if ($existing) {
        Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
        Write-Host "[*] Unregistered scheduled task: $taskName"
    }
    else {
        Write-Host "[*] Task already absent: $taskName"
    }
    $armed = Join-Path $deployDir 'armed.flag'
    if (Test-Path -LiteralPath $armed) { Remove-Item -LiteralPath $armed -Force -ErrorAction SilentlyContinue }
    exit 0
}

if ($Action -eq 'RunNow') {
    $t = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    if (-not $t) {
        throw "Task '$taskName' is not registered. Arm Backup first (Register), then RunNow."
    }
    Assert-TaskRunsAsSystem -Task $t
    if ($t.State -eq 'Disabled') {
        Enable-RollbackTaskHard -Name $taskName
        Write-Host '[*] Task was Disabled — re-enabled'
    }
    Start-ScheduledTask -TaskName $taskName
    Write-Host "[*] Started '$taskName' as $($t.Principal.UserId) (SYSTEM — not your RDP user)."
    Write-Host '[*] Watch %ProgramData%\nextGPU\logs\security-rollback.log'
    exit 0
}

# ---------- Register (always-on while armed) ----------
if ($DelayMinutes -lt 1) { $DelayMinutes = 1 }
if ($RepeatMinutes -lt 5) { $RepeatMinutes = 5 }

$repo = Get-RepoRoot
Write-Host "[*] Repo root: $repo"
$rollbackScript = Publish-RollbackBundle -RepoRoot $repo

$psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$psArgs = "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$rollbackScript`" -RequireSystem"

# Escape for Task Scheduler XML
function Escape-Xml([string]$s) {
    ($s -replace '&', '&amp;' -replace '<', '&lt;' -replace '>', '&gt;' -replace '"', '&quot;')
}

$exeXml = Escape-Xml $psExe
$argXml = Escape-Xml $psArgs
$bootDelay = 'PT{0}M' -f $DelayMinutes
$repInterval = 'PT{0}M' -f $RepeatMinutes
# Indefinite repetition (1 year rolling; task stays until Unregister)
$repDuration = 'P3650D'
# UTC with Z — required for reliable TimeTrigger scheduling
$startBoundary = (Get-Date).ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")

$xml = @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Author>NextGPU</Author>
    <Description>Break-glass SECURITY rollback as NT AUTHORITY\SYSTEM (S-1-5-18). Not Admin / not interactive user. Boot+$DelayMinutes min and every $RepeatMinutes min while registered. Unregister when harden is stable.</Description>
    <URI>\$taskName</URI>
  </RegistrationInfo>
  <Triggers>
    <BootTrigger>
      <Enabled>true</Enabled>
      <Delay>$bootDelay</Delay>
      <ExecutionTimeLimit>PT2H</ExecutionTimeLimit>
    </BootTrigger>
    <TimeTrigger>
      <Enabled>true</Enabled>
      <StartBoundary>$startBoundary</StartBoundary>
      <Repetition>
        <Interval>$repInterval</Interval>
        <Duration>$repDuration</Duration>
        <StopAtDurationEnd>false</StopAtDurationEnd>
      </Repetition>
      <ExecutionTimeLimit>PT2H</ExecutionTimeLimit>
    </TimeTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>S-1-5-18</UserId>
      <RunLevel>HighestAvailable</RunLevel>
      <LogonType>ServiceAccount</LogonType>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings>
      <StopOnIdleEnd>false</StopOnIdleEnd>
      <RestartOnIdle>false</RestartOnIdle>
    </IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <DisallowStartOnRemoteAppSession>false</DisallowStartOnRemoteAppSession>
    <UseUnifiedSchedulingEngine>true</UseUnifiedSchedulingEngine>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT2H</ExecutionTimeLimit>
    <Priority>4</Priority>
    <RestartOnFailure>
      <Interval>PT1M</Interval>
      <Count>5</Count>
    </RestartOnFailure>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>$exeXml</Command>
      <Arguments>$argXml</Arguments>
      <WorkingDirectory>$(Escape-Xml $deployDir)</WorkingDirectory>
    </Exec>
  </Actions>
</Task>
"@

$xmlPath = Join-Path $env:TEMP ("nextgpu-security-rollback-task-{0}.xml" -f [guid]::NewGuid().ToString('N'))
# UTF-16 LE with BOM for schtasks / Task Scheduler
$utf16 = New-Object System.Text.UnicodeEncoding $false, $true
[System.IO.File]::WriteAllText($xmlPath, $xml, $utf16)

$existing = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
if ($existing) {
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
}

try {
    # Read UTF-16 XML as written (Get-Content can corrupt encoding on some hosts)
    $xmlText = [System.IO.File]::ReadAllText($xmlPath, [System.Text.Encoding]::Unicode)
    Register-ScheduledTask -TaskName $taskName -Xml $xmlText -Force | Out-Null
}
catch {
    Write-Warning "Register-ScheduledTask -Xml failed: $($_.Exception.Message) — trying schtasks.exe"
    $create = Start-Process -FilePath 'schtasks.exe' `
        -ArgumentList "/Create /TN `"$taskName`" /XML `"$xmlPath`" /F" `
        -Wait -PassThru -WindowStyle Hidden
    if ($create.ExitCode -ne 0) {
        throw "Failed to register task (exit $($create.ExitCode))"
    }
}
finally {
    Remove-Item -LiteralPath $xmlPath -Force -ErrorAction SilentlyContinue
}

$registered = Get-ScheduledTask -TaskName $taskName -ErrorAction Stop
Assert-TaskRunsAsSystem -Task $registered
Enable-RollbackTaskHard -Name $taskName

# Confirm still enabled
$registered = Get-ScheduledTask -TaskName $taskName -ErrorAction Stop
if ($registered.State -eq 'Disabled') {
    throw "Task registered but State=Disabled — cannot guarantee always-run"
}

$armed = Join-Path $deployDir 'armed.flag'
Set-Content -LiteralPath $armed -Value @(
    "armed=$(Get-Date -Format o)"
    "delayMinutes=$DelayMinutes"
    "repeatMinutes=$RepeatMinutes"
    "script=$rollbackScript"
    'runAs=NT AUTHORITY\SYSTEM'
    'sid=S-1-5-18'
    'alwaysOn=boot+interval+restartOnFailure+enabled'
    'note=Not tied to Admin or any interactive user'
) -Encoding ASCII

Write-Host "[*] Registered scheduled task: $taskName (Enabled=$($registered.State -ne 'Disabled'))"
Write-Host "[*] RunAs: $($registered.Principal.UserId) (SYSTEM S-1-5-18 — not Admin / not RDP user)"
Write-Host "[*] Triggers: AtStartup + $bootDelay  AND  every $repInterval (keeps running while armed)"
Write-Host "[*] RestartOnFailure: 5 x PT1M; StartWhenAvailable=true"
Write-Host "[*] Script: $rollbackScript (-RequireSystem)"
Write-Host '[!] While armed, rollback re-applies on boot and on the interval — Unregister when harden is OK.'
Write-Host '[!] RunNow = Start-ScheduledTask as SYSTEM.'
exit 0
