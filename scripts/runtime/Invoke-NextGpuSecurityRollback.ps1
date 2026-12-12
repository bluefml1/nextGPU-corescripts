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

function Quote-Arg([string]$s) {
    if ($null -eq $s) { return '""' }
    if ($s -match '[\s"]') { return '"' + ($s -replace '"', '""') + '"' }
    return $s
}

function Invoke-BundleFile {
    param(
        [Parameter(Mandatory)][string]$FileName,
        [string[]]$ArgumentList = @(),
        [switch]$SoftFail
    )
    $root = Get-BundleRoot
    $path = Join-Path $root $FileName
    if (-not (Test-Path -LiteralPath $path)) {
        Write-RollLog "WARN: bundle script missing: $path"
        if ($SoftFail) { [void]$skip.Add("missing:$FileName"); return $true }
        [void]$fail.Add("missing:$FileName")
        return $false
    }
    $ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    # Single ArgumentList string — PS 5.1 Start-Process array form is unreliable.
    $parts = @(
        '-NoLogo', '-NoProfile', '-NonInteractive',
        '-ExecutionPolicy', 'Bypass',
        '-File', (Quote-Arg $path)
    ) + @($ArgumentList | ForEach-Object { Quote-Arg $_ })
    $argLine = $parts -join ' '
    $p = Start-Process -FilePath $ps -ArgumentList $argLine -Wait -PassThru -WindowStyle Hidden
    $code = 0
    if ($null -ne $p -and $null -ne $p.ExitCode) { $code = [int]$p.ExitCode }
    Write-RollLog ("Bundle {0} exit={1}" -f $FileName, $code)
    if ($code -eq 0) { [void]$done.Add($FileName); return $true }
    if ($SoftFail) {
        Write-RollLog ("Bundle soft-fail OK to continue: {0}" -f $FileName)
        [void]$skip.Add("${FileName}:exit$code")
        return $true
    }
    [void]$fail.Add("${FileName}:exit$code")
    return $false
}

function Set-AdminSystemFileAcl {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return }
    try {
        $acl = Get-Acl -LiteralPath $Path
        $acl.SetAccessRuleProtection($true, $false)
        foreach ($sid in @('S-1-5-18', 'S-1-5-32-544')) {
            $id = New-Object System.Security.Principal.SecurityIdentifier($sid)
            $rights = if (Test-Path -LiteralPath $Path -PathType Container) {
                [System.Security.AccessControl.FileSystemRights]::FullControl
            } else {
                [System.Security.AccessControl.FileSystemRights]::FullControl
            }
            $inherit = if (Test-Path -LiteralPath $Path -PathType Container) {
                [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
            } else {
                [System.Security.AccessControl.InheritanceFlags]::None
            }
            $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule(
                $id, $rights, $inherit, 'None', 'Allow')))
        }
        Set-Acl -LiteralPath $Path -AclObject $acl
        Write-RollLog "Re-locked SYSTEM+Admins: $Path"
        [void]$done.Add("resecure:$Path")
    }
    catch {
        Write-RollLog ("Re-lock WARN {0}: {1}" -f $Path, $_.Exception.Message)
    }
}

function Reset-TreeAcl {
    <#
      Undo Lock-SunshineSecurity / Lock-NextGpuServicePaths: reset NTFS ACL to inherited
      from parent for the whole tree (matches 1.5 / 1.7).
    #>
    param([string]$Path)
    if (-not $Path -or -not (Test-Path -LiteralPath $Path)) { return }
    try {
        # Re-enable inheritance on the root first, then reset descendants.
        $acl = Get-Acl -LiteralPath $Path
        $acl.SetAccessRuleProtection($false, $true)
        Set-Acl -LiteralPath $Path -AclObject $acl
        & icacls.exe $Path /reset /T /C /Q 2>$null | Out-Null
        Write-RollLog "ACL reset /T (undo 1.5/1.7): $Path"
        [void]$done.Add("acl-reset:$Path")
    }
    catch {
        Write-RollLog ("ACL reset FAIL {0}: {1}" -f $Path, $_.Exception.Message)
        [void]$fail.Add("acl-reset:$Path")
    }
}

function Remove-PrincipalAces {
    param([string]$Path, [string[]]$Principals)
    if (-not (Test-Path -LiteralPath $Path)) { return }
    foreach ($prin in $Principals) {
        $isUser = [bool](Get-LocalUser -Name $prin -ErrorAction SilentlyContinue)
        $isGroup = [bool](Get-LocalGroup -Name $prin -ErrorAction SilentlyContinue)
        if (-not $isUser -and -not $isGroup) { continue }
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

# ----- Tab 1 Host: RDP + deny logon clear (break-glass; undoes 1.11 Apply) -----
Write-RollLog '--- Tab1 Host: RDP + deny-interactive clear ---'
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
# Hard fail (not SoftFail): deny-logon clear is critical for RDP recovery; non-zero feeds RestartOnFailure.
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
        Reset-TreeAcl -Path $r
    }
    # After /reset on ProgramData\nextGPU, secrets would be world-readable via inheritance.
    # Re-lock DPAPI stores + rollback bundle to SYSTEM+Administrators only.
    foreach ($secretName in @('admincred.dat', 'steam-user.cred', 'sunshine-webui.cred')) {
        Set-AdminSystemFileAcl -Path (Join-Path $pd $secretName)
    }
    $bundleDir = Join-Path $pd 'security-rollback'
    if (Test-Path -LiteralPath $bundleDir) {
        Set-AdminSystemFileAcl -Path $bundleDir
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
$isoUsers = @('nextGPU', 'nextGPU-steam', 'NextGPUSteam')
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
    $steamPrincipals = @('nextGPU', 'nextGPU-steam', 'NextGPU-Admin', 'NextGPUSteam')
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
# SoftFail: SKU without AppLocker module still gets SrpV2 wipe below.
$null = Invoke-BundleFile -FileName 'Clear-NextGpuAppControl.ps1' -SoftFail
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

# SoftFail: missing profile or nextGPU logged-on must not abort the whole rollback.
$null = Invoke-BundleFile -FileName 'Enable-NextGpuConstrainedLanguage.ps1' -ArgumentList @('-Disable') -SoftFail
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

# Non-zero only for critical unlock failures so Task Scheduler RestartOnFailure retries.
$critical = @(
    $fail | Where-Object {
        $_ -eq 'RDP' -or
        $_ -like 'Set-NextGpuDenyInteractiveLogon*' -or
        $_ -like 'missing:Set-NextGpuDenyInteractiveLogon*'
    }
)
if ($critical.Count -gt 0) {
    Write-RollLog ("CRITICAL FAIL -> exit 1 (restart-on-failure): {0}" -f ($critical -join ', '))
    exit 1
}
exit 0
