#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Break-glass: roll back ALL Security-tab harden settings (machine-wide, prefer SYSTEM).

.DESCRIPTION
  Maps to NextGPU Security UI tabs 1-4. Runs as NT AUTHORITY\SYSTEM via scheduled task.

  ROLLS BACK:
    Status/Host:  RDP enable; deny-interactive clear; Sunshine/NextGPU path ACL inheritance;
                  UAC ConsentPromptBehaviorUser -> 3
    Steam:        session-appid clear; profile isolation ACE remove; Steam library ACE remove
                  (nextGPU / nextGPU-steam / NextGPU-Admin)
    App control:  AppLocker NotConfigured + SrpV2 remove; CLM disable for nextGPU
    Verify:       clear endsession-reset-pending.flag; clear verify last-result.json

  ALSO: remove HKLM IFEO Debugger entries that point at NextGPU.Launcher --play-elevated

  DOES NOT (irreversible / would break host worse than lockout):
    - Delete nextGPU / nextGPU-steam / NextGPU-Admin accounts
    - Uninstall NextGPUService
    - Un-rotate Sunshine Web UI or Admin passwords (1.6 / 1.9)
    - Remove NextGPURestricted group membership (optional soft: leave as-is)
#>
param(
    [switch]$SkipSteamAcl,
    [switch]$SkipServicePathAcl,
    [switch]$RequireSystem
)

$ErrorActionPreference = 'Continue'

$logDir = Join-Path $env:ProgramData 'nextGPU\logs'
$pd = Join-Path $env:ProgramData 'nextGPU'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$log = Join-Path $logDir 'security-rollback.log'
$done = New-Object System.Collections.Generic.List[string]
$skip = New-Object System.Collections.Generic.List[string]
$fail = New-Object System.Collections.Generic.List[string]

function Write-RollLog([string]$Message) {
    $line = '[{0}] {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Message
    try { Add-Content -LiteralPath $log -Value $line -Encoding UTF8 } catch { }
    Write-Host $line
}

function Test-IsLocalSystem {
    try {
        return ([Security.Principal.WindowsIdentity]::GetCurrent().User.Value -eq 'S-1-5-18')
    }
    catch { return $false }
}

function Get-BundleRoot {
    $here = $PSScriptRoot
    if ($here -and (Test-Path -LiteralPath (Join-Path $here 'Clear-NextGpuAppControl.ps1'))) {
        return $here
    }
    $deploy = Join-Path $env:ProgramData 'nextGPU\security-rollback'
    if (Test-Path -LiteralPath (Join-Path $deploy 'Clear-NextGpuAppControl.ps1')) {
        return $deploy
    }
    if ($here) { return $here }
    return $deploy
}

function Invoke-BundleFile {
    param(
        [Parameter(Mandatory)][string]$FileName,
        [string[]]$ArgumentList = @()
    )
    $root = Get-BundleRoot
    $path = Join-Path $root $FileName
    if (-not (Test-Path -LiteralPath $path)) {
        Write-RollLog "WARN: bundle script missing: $path"
        [void]$fail.Add("missing:$FileName")
        return $false
    }
    $ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $argLine = @('-NoLogo', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $path) + $ArgumentList
    $p = Start-Process -FilePath $ps -ArgumentList $argLine -Wait -PassThru -WindowStyle Hidden
    $code = 0
    if ($null -ne $p -and $null -ne $p.ExitCode) { $code = [int]$p.ExitCode }
    Write-RollLog ("Bundle {0} exit={1}" -f $FileName, $code)
    if ($code -eq 0) { [void]$done.Add($FileName); return $true }
    [void]$fail.Add("${FileName}:exit$code")
    return $false
}

function Restore-PathInheritance {
    param([string]$Path, [switch]$RecurseChildren)
    if (-not $Path -or -not (Test-Path -LiteralPath $Path)) { return }
    try {
        $acl = Get-Acl -LiteralPath $Path
        $acl.SetAccessRuleProtection($false, $true)
        Set-Acl -LiteralPath $Path -AclObject $acl
        Write-RollLog "Inheritance ON: $Path"
        [void]$done.Add("acl-inherit:$Path")
        if ($RecurseChildren) {
            Get-ChildItem -LiteralPath $Path -Directory -ErrorAction SilentlyContinue | Select-Object -First 50 | ForEach-Object {
                try {
                    $c = Get-Acl -LiteralPath $_.FullName
                    $c.SetAccessRuleProtection($false, $true)
                    Set-Acl -LiteralPath $_.FullName -AclObject $c
                }
                catch { }
            }
        }
    }
    catch {
        Write-RollLog ("Inheritance FAIL {0}: {1}" -f $Path, $_.Exception.Message)
        [void]$fail.Add("acl-inherit:$Path")
    }
}

function Remove-PrincipalAces {
    param([string]$Path, [string[]]$Principals)
    if (-not (Test-Path -LiteralPath $Path)) { return }
    foreach ($prin in $Principals) {
        if (-not (Get-LocalUser -Name $prin -ErrorAction SilentlyContinue)) { continue }
        & icacls.exe $Path /remove:g $prin /T /C /Q 2>$null | Out-Null
        & icacls.exe $Path /remove:d $prin /T /C /Q 2>$null | Out-Null
    }
}

# ========== START ==========
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$isSystem = Test-IsLocalSystem
Write-RollLog '=== NextGPU security rollback (full Security tabs) start ==='
Write-RollLog ("Identity: {0}  SID={1}  IsSYSTEM={2}" -f $identity.Name, $identity.User.Value, $isSystem)
Write-RollLog ("BundleRoot: {0}" -f (Get-BundleRoot))

if ($RequireSystem -and -not $isSystem) {
    Write-RollLog 'ERROR: -RequireSystem but not NT AUTHORITY\SYSTEM. Use Register ... -Action RunNow.'
    exit 2
}
if (-not $isSystem) {
    Write-RollLog 'WARN: Not SYSTEM (manual run). Prefer Task Scheduler RunNow for boot parity.'
}

# ----- Tab 1 Host: RDP + deny logon (1.x recovery / retired deny) -----
Write-RollLog '--- Tab1 Host: RDP + deny-interactive ---'
try {
    Set-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server' `
        -Name 'fDenyTSConnections' -Value 0 -Type DWord -Force
    Set-Service -Name TermService -StartupType Automatic -ErrorAction SilentlyContinue
    Start-Service -Name TermService -ErrorAction SilentlyContinue
    Enable-NetFirewallRule -DisplayGroup 'Remote Desktop' -ErrorAction SilentlyContinue
    netsh advfirewall firewall set rule group='remote desktop' new enable=Yes | Out-Null
    Write-RollLog 'RDP re-enabled (fDenyTSConnections=0, TermService, firewall)'
    [void]$done.Add('RDP')
}
catch {
    Write-RollLog ("RDP ERROR: {0}" -f $_.Exception.Message)
    [void]$fail.Add('RDP')
}
$null = Invoke-BundleFile -FileName 'Set-NextGpuDenyInteractiveLogon.ps1'

# ----- Tab 1 Host: 1.5 / 1.7 path ACL locks -----
Write-RollLog '--- Tab1 Host: 1.5/1.7 Sunshine + service path ACL ---'
if (-not $SkipServicePathAcl) {
    $lockRoots = @(
        (Join-Path $env:ProgramFiles 'Sunshine'),
        (Join-Path ${env:ProgramFiles(x86)} 'Sunshine'),
        (Join-Path $env:ProgramData 'Sunshine'),
        (Join-Path $env:ProgramFiles 'NextGPU'),
        $pd
    ) | Where-Object { $_ -and (Test-Path -LiteralPath $_) }
    foreach ($r in $lockRoots) {
        Restore-PathInheritance -Path $r -RecurseChildren:($r -notlike '*\nextGPU')
    }
}
else {
    [void]$skip.Add('service-path-acl')
}

# ----- Tab 1 Host: 1.8 UAC -----
Write-RollLog '--- Tab1 Host: 1.8 UAC rental policy ---'
try {
    $uacPath = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
    New-Item -Path $uacPath -Force | Out-Null
    Set-ItemProperty -LiteralPath $uacPath -Name 'ConsentPromptBehaviorUser' -Value 3 -Type DWord -Force
    Write-RollLog 'UAC ConsentPromptBehaviorUser=3 (undo 1.8 Apply)'
    [void]$done.Add('UAC-1.8')
}
catch {
    Write-RollLog ("UAC ERROR: {0}" -f $_.Exception.Message)
    [void]$fail.Add('UAC')
}

# ----- Tab 1 irreversible -----
[void]$skip.Add('1.1/1.2/1.3 accounts kept (not deleted)')
[void]$skip.Add('1.4 NextGPUService kept (not uninstalled)')
[void]$skip.Add('1.6/1.9 password rotates cannot be undone')

# ----- Tab 2 Steam: 2.6 session AppID -----
Write-RollLog '--- Tab2 Steam: session AppID + ACL + profiles ---'
try {
    $appIdPath = Join-Path $pd 'session-appid.txt'
    # Match Set-NextGpuSessionAppId -Clear
    New-Item -ItemType Directory -Force -Path $pd | Out-Null
    Set-Content -LiteralPath $appIdPath -Value 'off' -Encoding ASCII -Force
    Write-RollLog 'session-appid.txt set to off (2.6)'
    [void]$done.Add('session-appid')
}
catch {
    Write-RollLog ("session-appid ERROR: {0}" -f $_.Exception.Message)
    [void]$fail.Add('session-appid')
}

# ----- Tab 2: 2.3 profile isolation -----
$isoUsers = @('nextGPU', 'nextGPU-steam')
foreach ($u in $isoUsers) {
    $prof = Join-Path $env:SystemDrive "Users\$u"
    if (Test-Path -LiteralPath $prof) {
        Remove-PrincipalAces -Path $prof -Principals $isoUsers
        Write-RollLog "Profile isolation ACEs removed (best-effort): $prof"
        [void]$done.Add("profile-iso:$u")
    }
}

# ----- Tab 2: 2.2 Steam library ACL -----
if (-not $SkipSteamAcl) {
    $steamPrincipals = @('nextGPU', 'nextGPU-steam', 'NextGPU-Admin')
    $steamTargets = New-Object System.Collections.Generic.List[string]
    foreach ($L in @('C', 'D', 'E', 'F', 'G', 'H', 'I', 'J', 'K', 'L', 'M', 'N', 'Z')) {
        foreach ($rel in @(
                'SteamLibrary',
                'SteamLibrary\steamapps',
                'SteamLibrary\steamapps\common',
                'Steam',
                'Steam\steamapps',
                'Steam\steamapps\common',
                'Games\Steam',
                'Games\Steam\steamapps'
            )) {
            $p = "${L}:\$rel"
            if (Test-Path -LiteralPath $p) { [void]$steamTargets.Add($p) }
        }
    }
    $pf86 = ${env:ProgramFiles(x86)}
    if ($pf86) {
        foreach ($rel in @('Steam', 'Steam\steamapps', 'Steam\steamapps\common')) {
            $p = Join-Path $pf86 $rel
            if (Test-Path -LiteralPath $p) { [void]$steamTargets.Add($p) }
        }
    }
    foreach ($t in ($steamTargets | Select-Object -Unique)) {
        Remove-PrincipalAces -Path $t -Principals $steamPrincipals
        Write-RollLog "Steam ACL principals removed (2.2 best-effort): $t"
        [void]$done.Add("steam-acl:$t")
    }
}
else {
    [void]$skip.Add('steam-acl')
}

# ----- Tab 3 App control: 3.2-3.7 AppLocker + 3.5 CLM -----
Write-RollLog '--- Tab3 App control: AppLocker + CLM ---'
$null = Invoke-BundleFile -FileName 'Clear-NextGpuAppControl.ps1'
try {
    $srp = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\SrpV2'
    if (Test-Path -LiteralPath $srp) {
        Remove-Item -LiteralPath $srp -Recurse -Force -ErrorAction SilentlyContinue
        Write-RollLog 'Removed SrpV2 AppLocker policy key'
        [void]$done.Add('SrpV2')
    }
    $gen = Join-Path (Get-BundleRoot) 'generated-applocker.xml'
    # also repo copy if present under ProgramData
    $gen2 = Join-Path $env:ProgramData 'nextGPU\security-rollback\generated-applocker.xml'
    foreach ($g in @($gen, $gen2)) {
        if (Test-Path -LiteralPath $g) {
            Remove-Item -LiteralPath $g -Force -ErrorAction SilentlyContinue
        }
    }
}
catch {
    Write-RollLog ("AppLocker registry WARN: {0}" -f $_.Exception.Message)
}

$null = Invoke-BundleFile -FileName 'Enable-NextGpuConstrainedLanguage.ps1' -ArgumentList @('-Disable')
[void]$skip.Add('3.1 AppIDSvc left running (needed for AppLocker clear; not a lockout risk)')

# ----- IFEO (related elevate path; clear NextGPU.Launcher debuggers) -----
Write-RollLog '--- IFEO NextGPU.Launcher --play-elevated ---'
try {
    $ifeoRoot = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options'
    $cleared = 0
    if (Test-Path -LiteralPath $ifeoRoot) {
        Get-ChildItem -LiteralPath $ifeoRoot -ErrorAction SilentlyContinue | ForEach-Object {
            try {
                $dbg = (Get-ItemProperty -LiteralPath $_.PSPath -Name Debugger -ErrorAction SilentlyContinue).Debugger
                if ($dbg -and ($dbg -match 'NextGPU\.Launcher' -or $dbg -match '--play-elevated')) {
                    Remove-Item -LiteralPath $_.PSPath -Recurse -Force -ErrorAction SilentlyContinue
                    Write-RollLog ("Cleared IFEO: {0}" -f $_.PSChildName)
                    $cleared++
                }
            }
            catch { }
        }
    }
    [void]$done.Add("IFEO-cleared:$cleared")
}
catch {
    Write-RollLog ("IFEO WARN: {0}" -f $_.Exception.Message)
    [void]$fail.Add('IFEO')
}

# ----- Tab 4 Verify: 4.3 pending flag + verify chip state -----
Write-RollLog '--- Tab4 Verify: EndSession pending + verify result ---'
try {
    $pending = Join-Path $pd 'endsession-reset-pending.flag'
    if (Test-Path -LiteralPath $pending) {
        Remove-Item -LiteralPath $pending -Force
        Write-RollLog 'Cleared endsession-reset-pending.flag (undo 4.3 queue)'
        [void]$done.Add('endsession-pending')
    }
    else {
        Write-RollLog 'No endsession-reset-pending.flag'
    }
}
catch {
    Write-RollLog ("endsession-pending ERROR: {0}" -f $_.Exception.Message)
    [void]$fail.Add('endsession-pending')
}

try {
    $last = Join-Path $pd 'verify\last-result.json'
    if (Test-Path -LiteralPath $last) {
        Remove-Item -LiteralPath $last -Force
        Write-RollLog 'Cleared verify\last-result.json (Status chips reset)'
        [void]$done.Add('verify-last-result')
    }
}
catch {
    Write-RollLog ("verify last-result WARN: {0}" -f $_.Exception.Message)
}

# Keep baseline.json — ops can refresh; deleting would force recreate on next verify
[void]$skip.Add('verify baseline.json kept (re-run 4.2 after re-harden)')

# ========== SUMMARY ==========
Write-RollLog '=== SUMMARY (Security tabs coverage) ==='
Write-RollLog ("DONE ({0}): {1}" -f $done.Count, ($done -join ' | '))
Write-RollLog ("SKIP ({0}): {1}" -f $skip.Count, ($skip -join ' | '))
if ($fail.Count -gt 0) {
    Write-RollLog ("FAIL ({0}): {1}" -f $fail.Count, ($fail -join ' | '))
}
Write-RollLog '=== NextGPU security rollback done ==='
Write-RollLog ("Log: {0}" -f $log)
exit 0
