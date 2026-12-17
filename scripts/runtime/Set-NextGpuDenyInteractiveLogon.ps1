#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Hide NextGPU-Admin, nextGPU-steam, and NextGPU-Authority on the sign-in screen.
  NextGPU-Admin keeps interactive logon and RDP. NextGPU-Authority can still be denied RDP.

.DESCRIPTION
  Apply: add the target account SID to SeDenyInteractiveLogonRight and
  SeDenyRemoteInteractiveLogonRight (merge — keeps Guest / other entries).
  Keeps SeRemoteInteractiveLogonRight = Administrators + Remote Desktop Users.

  Safeguards (Apply):
  - Refuses if the current interactive user is the account being denied
  - Requires at least one other local Administrators member that can still log on
  - When denying NextGPU-Authority, enables built-in Administrator as break-glass
  - Does not remove Administrators from RDP allow

  Clear: empties both deny lists and restores RDP allow (break-glass / rollback).
  StatusOnly: print current USER_RIGHTS lines.

.PARAMETER Apply
  Deny console + RDP interactive logon for -AdminUser.

.PARAMETER Clear
  Remove all deny-interactive / deny-RDP entries (recovery). Default when no switch set.

.PARAMETER StatusOnly
  Show status and exit.

.PARAMETER AdminUser
  NextGPU-Admin (default) or NextGPU-Authority.
#>
[CmdletBinding(DefaultParameterSetName = 'Clear')]
param(
    [Parameter(ParameterSetName = 'Apply')]
    [switch]$Apply,

    [Parameter(ParameterSetName = 'Clear')]
    [switch]$Clear,

    [Parameter(ParameterSetName = 'Status')]
    [switch]$StatusOnly,

    [ValidateSet('NextGPU-Admin', 'NextGPU-Authority')]
    [string]$AdminUser = 'NextGPU-Admin'
)

$ErrorActionPreference = 'Stop'

# Default parameter set is Clear; allow bare script (rollback) to clear.
if ($PSCmdlet.ParameterSetName -eq 'Clear' -and -not $Clear.IsPresent -and -not $Apply.IsPresent -and -not $StatusOnly.IsPresent) {
    $Clear = $true
}

function Export-UserRightsInf {
    param([string]$CfgPath)
    if (Test-Path -LiteralPath $CfgPath) { Remove-Item -LiteralPath $CfgPath -Force -ErrorAction SilentlyContinue }
    $export = Start-Process -FilePath 'secedit.exe' -ArgumentList @('/export', '/cfg', $CfgPath, '/areas', 'USER_RIGHTS', '/quiet') `
        -Wait -PassThru -WindowStyle Hidden
    if ($export.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $CfgPath)) {
        throw "secedit /export failed (exit $($export.ExitCode)). Run elevated."
    }
}

function Import-UserRightsInf {
    param(
        [string]$CfgPath,
        [string]$DbPath
    )
    if (Test-Path -LiteralPath $DbPath) { Remove-Item -LiteralPath $DbPath -Force -ErrorAction SilentlyContinue }
    $configure = Start-Process -FilePath 'secedit.exe' -ArgumentList @(
        '/configure', '/db', $DbPath, '/cfg', $CfgPath, '/areas', 'USER_RIGHTS'
    ) -Wait -PassThru -WindowStyle Hidden
    if ($configure.ExitCode -ne 0) {
        throw "secedit /configure failed (exit $($configure.ExitCode))"
    }
}

function Show-InteractiveLogonStatus {
    $cfg = Join-Path $env:TEMP ("nextgpu-deny-status-{0}.inf" -f [guid]::NewGuid().ToString('n'))
    try {
        Export-UserRightsInf -CfgPath $cfg
        Write-Host '=== USER_RIGHTS (interactive / RDP) ==='
        Select-String -Path $cfg -Pattern 'SeDenyInteractiveLogonRight|SeDenyRemoteInteractiveLogonRight|SeRemoteInteractiveLogonRight|SeInteractiveLogonRight' |
            ForEach-Object { Write-Host $_.Line }
    }
    finally {
        Remove-Item -LiteralPath $cfg -Force -ErrorAction SilentlyContinue
    }

    Write-Host '=== Lock-screen hidden users (SpecialAccounts\UserList) ==='
    $userListKey = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\SpecialAccounts\UserList'
    if (Test-Path -LiteralPath $userListKey) {
        $props = Get-ItemProperty -LiteralPath $userListKey -ErrorAction SilentlyContinue
        foreach ($u in (@($AdminUser, 'NextGPU-Authority', 'nextGPU-steam') | Select-Object -Unique)) {
            $val = $props.$u
            Write-Host ("  {0} = {1}" -f $u, $(if ($null -eq $val) { '(visible / not set)' } elseif ($val -eq 0) { '0 (hidden)' } else { $val }))
        }
    }
    else {
        Write-Host '  (UserList key not present — all enabled users visible)'
    }

    Write-Host '=== Lock-screen shutdown policy (Policies\System) ==='
    $sysPol = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
    $swl = (Get-ItemProperty -LiteralPath $sysPol -Name 'ShutdownWithoutLogon' -ErrorAction SilentlyContinue).ShutdownWithoutLogon
    Write-Host ("  ShutdownWithoutLogon = {0}" -f $(if ($null -eq $swl) { '(not set)' } elseif ($swl -eq 0) { '0 (blocked on lock screen)' } else { "$swl (allowed on lock screen)" }))
}

function Get-PrivilegeSidTokens {
    param([string]$ValuePart)
    if ([string]::IsNullOrWhiteSpace($ValuePart)) { return @() }
    return @(
        $ValuePart.Split(',') |
            ForEach-Object { $_.Trim() } |
            Where-Object { $_ }
    )
}

function Format-PrivilegeSidList {
    param([string[]]$Tokens)
    $uniq = [System.Collections.Generic.List[string]]::new()
    foreach ($t in $Tokens) {
        if ([string]::IsNullOrWhiteSpace($t)) { continue }
        $norm = $t.Trim()
        if ($uniq -notcontains $norm) { [void]$uniq.Add($norm) }
    }
    return ($uniq -join ',')
}

function Set-PrivilegeLineInInf {
    param(
        [System.Collections.Generic.List[string]]$Lines,
        [string]$PrivilegeName,
        [string]$NewValue, # may be empty => "Name ="
        [ref]$Found
    )
    $Found.Value = $false
    $inPrivilege = $false
    for ($i = 0; $i -lt $Lines.Count; $i++) {
        $line = $Lines[$i]
        if ($line -match '^\s*\[Privilege Rights\]') {
            $inPrivilege = $true
            continue
        }
        if ($inPrivilege -and $line -match '^\s*\[') {
            $inPrivilege = $false
            continue
        }
        if ($inPrivilege -and $line -match ("^\s*" + [regex]::Escape($PrivilegeName) + "\s*=")) {
            if ([string]::IsNullOrWhiteSpace($NewValue)) {
                $Lines[$i] = "$PrivilegeName ="
            }
            else {
                $Lines[$i] = "$PrivilegeName = $NewValue"
            }
            $Found.Value = $true
            return
        }
    }
}

function Add-PrivilegeLineIfMissing {
    param(
        [System.Collections.Generic.List[string]]$Lines,
        [string]$PrivilegeName,
        [string]$NewValue
    )
    $insertAt = -1
    for ($i = 0; $i -lt $Lines.Count; $i++) {
        if ($Lines[$i] -match '^\s*\[Privilege Rights\]') {
            $insertAt = $i + 1
            break
        }
    }
    if ($insertAt -lt 0) {
        throw 'INF missing [Privilege Rights] section.'
    }
    $text = if ([string]::IsNullOrWhiteSpace($NewValue)) {
        "$PrivilegeName ="
    }
    else {
        "$PrivilegeName = $NewValue"
    }
    $Lines.Insert($insertAt, $text)
}

function Get-PrivilegeValueFromInf {
    param(
        [string[]]$RawLines,
        [string]$PrivilegeName
    )
    $inPrivilege = $false
    foreach ($line in $RawLines) {
        if ($line -match '^\s*\[Privilege Rights\]') {
            $inPrivilege = $true
            continue
        }
        if ($inPrivilege -and $line -match '^\s*\[') { break }
        if ($inPrivilege -and $line -match ("^\s*" + [regex]::Escape($PrivilegeName) + "\s*=\s*(.*)$")) {
            return $Matches[1].Trim()
        }
    }
    return $null
}

function Get-SidString {
    param($Sid)
    if ($null -eq $Sid) { return $null }
    if ($Sid -is [string]) { return $Sid }
    if ($Sid.PSObject.Properties['Value']) { return [string]$Sid.Value }
    return [string]$Sid
}

function Test-ApplySafeguards {
    param(
        [Parameter(Mandatory)]$AdminAccount
    )

    $adminSid = Get-SidString -Sid $AdminAccount.SID
    $current = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    $currentSid = $current.User.Value
    if ($currentSid -eq $adminSid) {
        if ($AdminUser -eq 'NextGPU-Admin') {
            throw @"
Refusing Apply: current process is $AdminUser ($currentSid).
Log on as NextGPU-Authority (or another Administrators member), then re-run Apply.
"@
        }
        # Authority deny while logged on as Authority is allowed — rights affect new logons only.
        Write-Host "[WARN] Applying deny while logged on as $AdminUser. This session stays until logoff/reboot; next logon will be blocked."
    }

    # Also block when the interactive console user is NextGPU-Admin (elevated token may differ).
    try {
        $explorer = Get-CimInstance Win32_Process -Filter "Name = 'explorer.exe'" -ErrorAction SilentlyContinue |
            Select-Object -First 1
        if ($explorer) {
            $owner = Invoke-CimMethod -InputObject $explorer -MethodName GetOwner -ErrorAction SilentlyContinue
            if ($owner -and $owner.User -eq $AdminUser -and $AdminUser -eq 'NextGPU-Admin') {
                throw "Refusing Apply: interactive desktop user is $AdminUser. Switch to NextGPU-Authority first."
            }
        }
    }
    catch {
        if ($_.Exception.Message -match '^Refusing Apply:') { throw }
    }

    $admins = @(Get-LocalGroupMember -Group 'Administrators' -ErrorAction Stop)
    $otherAdmins = @(
        $admins | Where-Object {
            $objClass = [string]$_.ObjectClass
            $sid = Get-SidString -Sid $_.SID
            ($objClass -eq 'User' -or $objClass -eq 'Microsoft.PowerShell.Commands.LocalPrincipal') -and
            $sid -and ($sid -ne $adminSid)
        }
    )
    # Fallback: any Administrators member whose name is not NextGPU-Admin
    if ($otherAdmins.Count -eq 0) {
        $otherAdmins = @(
            $admins | Where-Object {
                $name = [string]$_.Name
                $name -and ($name -notmatch ('\\' + [regex]::Escape($AdminUser) + '$')) -and ($name -ne $AdminUser)
            }
        )
    }
    if ($otherAdmins.Count -eq 0) {
        throw @"
Refusing Apply: no other local Administrators member besides $AdminUser.
Create/log on as NextGPU-Authority (or keep built-in Administrator), then Apply.
Otherwise you can lock yourself out of console/RDP.
"@
    }

    # When denying Authority, ensure built-in Administrator is enabled (break-glass).
    # NextGPU-Admin typically already has interactive deny, so without Administrator
    # there would be no interactive/RDP admin path left.
    if ($AdminUser -eq 'NextGPU-Authority') {
        $builtin = Get-LocalUser -Name 'Administrator' -ErrorAction SilentlyContinue
        if (-not $builtin) {
            throw 'Refusing Apply for NextGPU-Authority: built-in Administrator account missing.'
        }
        if (-not $builtin.Enabled) {
            Write-Host '[*] Enabling built-in Administrator as break-glass before denying Authority...'
            Enable-LocalUser -Name 'Administrator'
            Write-Host '[OK] Built-in Administrator enabled. Set a strong password if not already set.'
        }
        else {
            Write-Host '[OK] Built-in Administrator already enabled (break-glass).'
        }
    }

    Write-Host '[OK] Apply safeguards passed:'
    Write-Host ("     Current SID: {0}" -f $currentSid)
    Write-Host ("     Other admins: {0}" -f (($otherAdmins | ForEach-Object { $_.Name }) -join ', '))
}

if ($StatusOnly) {
    Show-InteractiveLogonStatus
    exit 0
}

$admin = Get-LocalUser -Name $AdminUser -ErrorAction SilentlyContinue
if (-not $admin) {
    throw "Local user '$AdminUser' not found. Create NextGPU-Admin (Security 1.1) before Apply/Clear."
}
$adminSidRaw = Get-SidString -Sid $admin.SID
if ([string]::IsNullOrWhiteSpace($adminSidRaw)) {
    throw "Could not resolve SID for '$AdminUser'."
}
$adminSidToken = if ($adminSidRaw.StartsWith('*')) { $adminSidRaw } else { '*' + $adminSidRaw }
$rdpAllow = '*S-1-5-32-544,*S-1-5-32-555' # Administrators + Remote Desktop Users

$cfgPath = Join-Path $env:TEMP ("nextgpu_deny_interactive_{0}.inf" -f [guid]::NewGuid().ToString('n'))
$dbPath = Join-Path $env:TEMP ("nextgpu_deny_interactive_{0}.sdb" -f [guid]::NewGuid().ToString('n'))

try {
    if ($Apply) {
        Test-ApplySafeguards -AdminAccount $admin
        Write-Host "[*] Applying hide on sign-in screen for $AdminUser ($adminSidToken)..."
        Export-UserRightsInf -CfgPath $cfgPath
        $raw = Get-Content -LiteralPath $cfgPath -Encoding Unicode
        $lines = [System.Collections.Generic.List[string]]::new()
        foreach ($l in $raw) { [void]$lines.Add($l) }

        # Remove $adminSidToken / $AdminUser from SeDenyInteractiveLogonRight: CreateProcessWithLogonW
        # requires interactive logon (otherwise fails with Win32 1385 ERROR_LOGON_TYPE_NOT_GRANTED).
        $existingDenyI = Get-PrivilegeValueFromInf -RawLines $raw -PrivilegeName 'SeDenyInteractiveLogonRight'
        $denyITokens = @(Get-PrivilegeSidTokens -ValuePart $existingDenyI | Where-Object {
            $_ -ne $adminSidToken -and
            $_ -ine $AdminUser -and
            $_ -inotlike "*\$AdminUser"
        })
        $mergedDenyI = Format-PrivilegeSidList -Tokens $denyITokens
        $foundDenyI = $false
        Set-PrivilegeLineInInf -Lines $lines -PrivilegeName 'SeDenyInteractiveLogonRight' -NewValue $mergedDenyI -Found ([ref]$foundDenyI)
        if (-not $foundDenyI) {
            Add-PrivilegeLineIfMissing -Lines $lines -PrivilegeName 'SeDenyInteractiveLogonRight' -NewValue $mergedDenyI
        }
        Write-Host ("     SeDenyInteractiveLogonRight = {0}" -f $mergedDenyI)

        # NextGPU-Admin is allowed to use RDP. Remove a previous deny for this account.
        # NextGPU-Authority stays denied for RDP when Apply targets that account.
        $existingDenyR = Get-PrivilegeValueFromInf -RawLines $raw -PrivilegeName 'SeDenyRemoteInteractiveLogonRight'
        $denyRTokens = @(Get-PrivilegeSidTokens -ValuePart $existingDenyR)
        if ($AdminUser -eq 'NextGPU-Admin') {
            $denyRTokens = @($denyRTokens | Where-Object {
                $_ -ne $adminSidToken -and
                $_ -ine $AdminUser -and
                $_ -inotlike "*\$AdminUser"
            })
        }
        elseif ($denyRTokens -notcontains $adminSidToken) {
            $denyRTokens = @($denyRTokens + $adminSidToken)
        }
        $mergedDenyR = Format-PrivilegeSidList -Tokens $denyRTokens
        $foundDenyR = $false
        Set-PrivilegeLineInInf -Lines $lines -PrivilegeName 'SeDenyRemoteInteractiveLogonRight' -NewValue $mergedDenyR -Found ([ref]$foundDenyR)
        if (-not $foundDenyR) {
            Add-PrivilegeLineIfMissing -Lines $lines -PrivilegeName 'SeDenyRemoteInteractiveLogonRight' -NewValue $mergedDenyR
        }
        Write-Host ("     SeDenyRemoteInteractiveLogonRight = {0}" -f $mergedDenyR)

        # Hide service accounts from Windows sign-in / lock screen without breaking CreateProcessWithLogonW.
        $userListKey = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\SpecialAccounts\UserList'
        if (-not (Test-Path -LiteralPath $userListKey)) {
            New-Item -Path $userListKey -Force | Out-Null
        }
        foreach ($hideUser in (@($AdminUser, 'NextGPU-Authority', 'nextGPU-steam') | Select-Object -Unique)) {
            New-ItemProperty -Path $userListKey -Name $hideUser -Value 0 -PropertyType DWord -Force | Out-Null
            Write-Host "     Hidden on sign-in screen: $hideUser (SpecialAccounts\UserList = 0)"
        }

        # Ensure ops can still RDP as Administrators / Remote Desktop Users.
        $remoteAllow = Get-PrivilegeValueFromInf -RawLines $raw -PrivilegeName 'SeRemoteInteractiveLogonRight'
        $remoteTokens = @(Get-PrivilegeSidTokens -ValuePart $remoteAllow)
        foreach ($need in @('*S-1-5-32-544', '*S-1-5-32-555')) {
            if ($remoteTokens -notcontains $need) { $remoteTokens = @($remoteTokens + $need) }
        }
        # Never leave NextGPU-Admin as the only way in via allow-list quirks — allow groups stay.
        $remoteMerged = Format-PrivilegeSidList -Tokens $remoteTokens
        if ([string]::IsNullOrWhiteSpace($remoteMerged)) { $remoteMerged = $rdpAllow }
        $foundRemote = $false
        Set-PrivilegeLineInInf -Lines $lines -PrivilegeName 'SeRemoteInteractiveLogonRight' -NewValue $remoteMerged -Found ([ref]$foundRemote)
        if (-not $foundRemote) {
            Add-PrivilegeLineIfMissing -Lines $lines -PrivilegeName 'SeRemoteInteractiveLogonRight' -NewValue $remoteMerged
        }

        Set-Content -LiteralPath $cfgPath -Value $lines -Encoding Unicode
        Import-UserRightsInf -CfgPath $cfgPath -DbPath $dbPath
        if ($AdminUser -eq 'NextGPU-Admin') {
            Write-Host "[OK] $AdminUser hidden on the sign-in screen. Interactive logon and RDP stay allowed."
            Write-Host '     Ops: use NextGPU-Authority (or another Administrators member).'
            Write-Host '     Service elevate as NextGPU-Admin is unchanged.'
        }
        else {
            Write-Host "[OK] $AdminUser denied RDP logon."
            Write-Host '     Ops break-glass: built-in Administrator (enabled by Apply).'
            Write-Host '     Current Authority session remains until logoff/reboot.'
        }
    }
    else {
        # Clear (default) — break-glass / security rollback
        Write-Host '[*] Clearing interactive/RDP deny lists (recovery)...'
        Export-UserRightsInf -CfgPath $cfgPath
        $raw = Get-Content -LiteralPath $cfgPath -Encoding Unicode
        $lines = [System.Collections.Generic.List[string]]::new()
        foreach ($l in $raw) { [void]$lines.Add($l) }

        foreach ($priv in @('SeDenyInteractiveLogonRight', 'SeDenyRemoteInteractiveLogonRight')) {
            $found = $false
            Set-PrivilegeLineInInf -Lines $lines -PrivilegeName $priv -NewValue '' -Found ([ref]$found)
            if (-not $found) {
                Add-PrivilegeLineIfMissing -Lines $lines -PrivilegeName $priv -NewValue ''
            }
        }

        $remoteAllow = Get-PrivilegeValueFromInf -RawLines $raw -PrivilegeName 'SeRemoteInteractiveLogonRight'
        $remoteTokens = @(Get-PrivilegeSidTokens -ValuePart $remoteAllow)
        foreach ($need in @('*S-1-5-32-544', '*S-1-5-32-555')) {
            if ($remoteTokens -notcontains $need) { $remoteTokens = @($remoteTokens + $need) }
        }
        $remoteMerged = Format-PrivilegeSidList -Tokens $remoteTokens
        if ([string]::IsNullOrWhiteSpace($remoteMerged)) { $remoteMerged = $rdpAllow }
        $foundRemote = $false
        Set-PrivilegeLineInInf -Lines $lines -PrivilegeName 'SeRemoteInteractiveLogonRight' -NewValue $remoteMerged -Found ([ref]$foundRemote)
        if (-not $foundRemote) {
            Add-PrivilegeLineIfMissing -Lines $lines -PrivilegeName 'SeRemoteInteractiveLogonRight' -NewValue $remoteMerged
        }

        Set-Content -LiteralPath $cfgPath -Value $lines -Encoding Unicode
        Import-UserRightsInf -CfgPath $cfgPath -DbPath $dbPath
        $userListKey = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\SpecialAccounts\UserList'
        if (Test-Path -LiteralPath $userListKey) {
            foreach ($u in (@($AdminUser, 'NextGPU-Authority', 'nextGPU-steam') | Select-Object -Unique)) {
                Remove-ItemProperty -LiteralPath $userListKey -Name $u -ErrorAction SilentlyContinue
            }
        }
        Write-Host 'Cleared SeDenyInteractiveLogonRight, SeDenyRemoteInteractiveLogonRight, and SpecialAccounts\UserList hides.'
        Write-Host 'Ensured SeRemoteInteractiveLogonRight allows Administrators + Remote Desktop Users.'
    }
}
finally {
    try { Remove-Item -LiteralPath $cfgPath -Force -ErrorAction SilentlyContinue } catch { }
    try { Remove-Item -LiteralPath $dbPath -Force -ErrorAction SilentlyContinue } catch { }
}

Show-InteractiveLogonStatus
