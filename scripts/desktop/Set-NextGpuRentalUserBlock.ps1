#Requires -Version 5.1
<#
.SYNOPSIS
  Restrict the nextGPU rental user: block shells/scripts and C: create/delete.
  Playnite and games stay launchable.

.DESCRIPTION
  Writes/clears %ProgramData%\nextGPU\rental-user-blocked.flag for operator UI status.

  This does NOT stop NextGPUService game/Playnite launches. Renters must still be able
  to play. It only hardens the rental desktop against shells/scripts and C: writes:

  - NTFS DENY execute on cmd/PowerShell/WScript/Terminal/Taskmgr for the rental SID
  - Kill already-open shell / Task Manager processes in the rental session
  - HKCU DisallowRun + DisableCMD + NoRun (Win+R) + DisableTaskMgr
  - NTFS DENY create/delete on C:\ trees; profile + Playnite/game folders stay usable

.PARAMETER Block
  Enable shell/script + C: restrictions.

.PARAMETER Unblock
  Clear the flag and remove those restrictions.

.PARAMETER Status
  Print blocked/unblocked status and exit.

.PARAMETER Reason
  Optional reason stored in the flag file.

.PARAMETER RentalUserName
  Local rental account (default nextGPU).

.PARAMETER SkipScheduledTask
  Do not register/unregister the logon re-apply task.

.PARAMETER SkipDiskLock
  Do not change C: create/delete ACLs (shell restrictions only).
#>
[CmdletBinding(DefaultParameterSetName = 'Status')]
param(
    [Parameter(ParameterSetName = 'Block')]
    [switch]$Block,

    [Parameter(ParameterSetName = 'Unblock')]
    [switch]$Unblock,

    [Parameter(ParameterSetName = 'Status')]
    [switch]$Status,

    [string]$Reason = 'operator',

    [string]$RentalUserName = 'nextGPU',

    [switch]$SkipScheduledTask,

    [switch]$SkipDiskLock
)

$ErrorActionPreference = 'Stop'
$ProgramDataDir = Join-Path $env:ProgramData 'nextGPU'
$FlagPath = Join-Path $ProgramDataDir 'rental-user-blocked.flag'
$AclMarkerPath = Join-Path $ProgramDataDir 'rental-user-block-acl.marker'
$LogDir = Join-Path $ProgramDataDir 'logs'
$LogFile = Join-Path $LogDir 'rental-user-block.log'
$TaskName = 'nextGPU-RentalUserBlockLogon'
$DisallowedExes = @(
    'cmd.exe',
    'powershell.exe',
    'powershell_ise.exe',
    'pwsh.exe',
    'wscript.exe',
    'cscript.exe',
    'mshta.exe',
    'WindowsTerminal.exe',
    'wt.exe',
    'bash.exe',
    'wsl.exe',
    'conhost.exe',
    'Taskmgr.exe',
    'taskmgr.exe',
    'regedit.exe',
    'regedt32.exe'
)

$ShellBinaryCandidates = @(
    "$env:SystemRoot\System32\cmd.exe"
    "$env:SystemRoot\SysWOW64\cmd.exe"
    "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
    "$env:SystemRoot\SysWOW64\WindowsPowerShell\v1.0\powershell.exe"
    "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell_ise.exe"
    "$env:SystemRoot\System32\wscript.exe"
    "$env:SystemRoot\SysWOW64\wscript.exe"
    "$env:SystemRoot\System32\cscript.exe"
    "$env:SystemRoot\SysWOW64\cscript.exe"
    "$env:SystemRoot\System32\mshta.exe"
    "$env:SystemRoot\SysWOW64\mshta.exe"
    "$env:SystemRoot\System32\Taskmgr.exe"
    "$env:SystemRoot\SysWOW64\Taskmgr.exe"
    "$env:SystemRoot\regedit.exe"
    "$env:SystemRoot\System32\regedt32.exe"
    "$env:LocalAppData\Microsoft\WindowsApps\wt.exe"
    "$env:ProgramFiles\WindowsApps"
    "$env:ProgramFiles\PowerShell\7\pwsh.exe"
    "${env:ProgramFiles(x86)}\PowerShell\7\pwsh.exe"
)

function Write-BlockLog {
    param([string]$Message, [string]$Level = 'INFO')
    $ts = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
    $line = "[$ts] [$Level] $Message"
    try {
        if (-not (Test-Path -LiteralPath $LogDir)) {
            New-Item -ItemType Directory -Path $LogDir -Force | Out-Null
        }
        Add-Content -LiteralPath $LogFile -Value $line -Encoding UTF8 -ErrorAction SilentlyContinue
    }
    catch { }
    Write-Host $line
}

function Test-RentalUserBlocked {
    return [bool](Test-Path -LiteralPath $FlagPath)
}

function Write-BlockFlag {
    param([string]$BlockReason)
    if (-not (Test-Path -LiteralPath $ProgramDataDir)) {
        New-Item -ItemType Directory -Path $ProgramDataDir -Force | Out-Null
    }
    $blockedAt = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    $lines = @(
        "BLOCKED_AT=$blockedAt"
        "REASON=$BlockReason"
        "USER=$RentalUserName"
    )
    $tmp = "$FlagPath.tmp"
    Set-Content -LiteralPath $tmp -Value $lines -Encoding ASCII
    Copy-Item -LiteralPath $tmp -Destination $FlagPath -Force
    Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
}

function Clear-BlockFlag {
    if (Test-Path -LiteralPath $FlagPath) {
        Remove-Item -LiteralPath $FlagPath -Force
    }
}

function Get-RentalUserSid {
    param([string]$UserName)
    $local = Get-LocalUser -Name $UserName -ErrorAction SilentlyContinue
    if (-not $local) { return $null }
    return $local.Sid.Value
}

function Get-RentalNtuserPath {
    param([string]$UserName)
    $profile = Join-Path $env:SystemDrive "Users\$UserName\NTUSER.DAT"
    if (Test-Path -LiteralPath $profile) { return $profile }
    return $null
}

function Invoke-RegExeLocal {
    param([Parameter(Mandatory)][string[]]$RegArguments)
    $escaped = ($RegArguments | ForEach-Object {
        if ($null -eq $_) { '""' }
        elseif ($_ -match '[\s"]') { '"' + ($_ -replace '"', '""') + '"' }
        else { $_ }
    }) -join ' '
    $output = cmd.exe /c "reg.exe $escaped 2>&1"
    $exitCode = $LASTEXITCODE
    $text = if ($null -eq $output) { '' } else { ($output | Out-String).Trim() }
    return @{ ExitCode = $exitCode; Output = $text }
}

function Ensure-RentalRestrictedGroup {
    param([string]$UserName)
    $ensure = Join-Path (Split-Path $PSScriptRoot -Parent) 'provisioning\Ensure-NextGpuRestrictedGroup.ps1'
    if (Test-Path -LiteralPath $ensure) {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $ensure -UserName $UserName | Out-Null
    }
    else {
        try {
            if (-not (Get-LocalGroup -Name 'NextGPURestricted' -ErrorAction SilentlyContinue)) {
                New-LocalGroup -Name 'NextGPURestricted' -Description 'nextGPU rental restrictions' | Out-Null
            }
            $member = Get-LocalGroupMember -Group 'NextGPURestricted' -Member $UserName -ErrorAction SilentlyContinue
            if (-not $member) {
                Add-LocalGroupMember -Group 'NextGPURestricted' -Member $UserName -ErrorAction SilentlyContinue
            }
        }
        catch {
            Write-BlockLog "Could not ensure NextGPURestricted membership: $($_.Exception.Message)" 'WARN'
        }
    }
}

function Set-ScriptShellPolicyOnHive {
    param(
        [Parameter(Mandatory)][string]$HiveRoot,
        [Parameter(Mandatory)][bool]$EnableBlock
    )

    $explorer = Join-Path $HiveRoot 'Software\Microsoft\Windows\CurrentVersion\Policies\Explorer'
    $disallowKey = Join-Path $explorer 'DisallowRun'
    $systemKey = Join-Path $HiveRoot 'Software\Policies\Microsoft\Windows\System'

    if ($EnableBlock) {
        if (-not (Test-Path -LiteralPath $explorer)) {
            New-Item -Path $explorer -Force | Out-Null
        }
        Set-ItemProperty -LiteralPath $explorer -Name 'DisallowRun' -Value 1 -Type DWord -Force
        Set-ItemProperty -LiteralPath $explorer -Name 'NoRun' -Value 1 -Type DWord -Force
        Set-ItemProperty -LiteralPath $explorer -Name 'NoClose' -Value 1 -Type DWord -Force
        # Hide Run from Start; blocks Win+R via Explorer policy.
        Set-ItemProperty -LiteralPath $explorer -Name 'NoTrayContextMenu' -Value 1 -Type DWord -Force
        if (Test-Path -LiteralPath $disallowKey) {
            Remove-Item -LiteralPath $disallowKey -Recurse -Force -ErrorAction SilentlyContinue
        }
        New-Item -Path $disallowKey -Force | Out-Null
        $i = 1
        foreach ($exe in $DisallowedExes) {
            New-ItemProperty -LiteralPath $disallowKey -Name "$i" -PropertyType String -Value $exe -Force | Out-Null
            $i++
        }
        if (-not (Test-Path -LiteralPath $systemKey)) {
            New-Item -Path $systemKey -Force | Out-Null
        }
        Set-ItemProperty -LiteralPath $systemKey -Name 'DisableCMD' -Value 2 -Type DWord -Force
        Set-ItemProperty -LiteralPath $systemKey -Name 'DisableTaskMgr' -Value 1 -Type DWord -Force
        Set-ItemProperty -LiteralPath $systemKey -Name 'DisableRegistryTools' -Value 1 -Type DWord -Force
    }
    else {
        if (Test-Path -LiteralPath $explorer) {
            foreach ($name in @('DisallowRun', 'NoRun', 'NoClose', 'NoTrayContextMenu')) {
                Remove-ItemProperty -LiteralPath $explorer -Name $name -ErrorAction SilentlyContinue
            }
        }
        if (Test-Path -LiteralPath $disallowKey) {
            Remove-Item -LiteralPath $disallowKey -Recurse -Force -ErrorAction SilentlyContinue
        }
        if (Test-Path -LiteralPath $systemKey) {
            foreach ($name in @('DisableCMD', 'DisableTaskMgr', 'DisableRegistryTools')) {
                Remove-ItemProperty -LiteralPath $systemKey -Name $name -ErrorAction SilentlyContinue
            }
        }
    }
}

function Apply-PolicyToRentalProfile {
    param([bool]$EnableBlock)

    $sid = Get-RentalUserSid -UserName $RentalUserName
    if (-not $sid) {
        Write-BlockLog "Local user '$RentalUserName' not found; flag gate still applies for NextGPUService." 'WARN'
        return
    }

    $livePath = "Registry::HKEY_USERS\$sid"
    if (Test-Path -LiteralPath $livePath) {
        Write-BlockLog "Applying script/shell policy on live hive HKU\$sid (EnableBlock=$EnableBlock)"
        Set-ScriptShellPolicyOnHive -HiveRoot $livePath -EnableBlock $EnableBlock
        return
    }

    $ntuser = Get-RentalNtuserPath -UserName $RentalUserName
    if (-not $ntuser) {
        Write-BlockLog "NTUSER.DAT for '$RentalUserName' not found; flag gate still applies." 'WARN'
        return
    }

    $hiveName = 'HKU\NextGPURentalBlock'
    Write-BlockLog "Loading offline hive $ntuser as $hiveName"
    [gc]::Collect(); [gc]::WaitForPendingFinalizers()
    $null = Invoke-RegExeLocal -RegArguments @('unload', $hiveName)
    $load = Invoke-RegExeLocal -RegArguments @('load', $hiveName, $ntuser)
    if ($load.ExitCode -ne 0) {
        Write-BlockLog "Could not load NTUSER.DAT: $($load.Output)" 'WARN'
        return
    }

    try {
        Set-ScriptShellPolicyOnHive -HiveRoot "Registry::$hiveName" -EnableBlock $EnableBlock
        Write-BlockLog "Offline hive policy applied (EnableBlock=$EnableBlock)"
    }
    finally {
        [gc]::Collect(); [gc]::WaitForPendingFinalizers()
        Start-Sleep -Milliseconds 400
        $unload = Invoke-RegExeLocal -RegArguments @('unload', $hiveName)
        if ($unload.ExitCode -ne 0) {
            Write-BlockLog "Could not unload ${hiveName}: $($unload.Output)" 'WARN'
        }
    }
}

function Get-ShellBinaryPaths {
    $paths = New-Object System.Collections.Generic.List[string]
    foreach ($p in $ShellBinaryCandidates) {
        if ([string]::IsNullOrWhiteSpace($p)) { continue }
        if (Test-Path -LiteralPath $p -PathType Leaf) {
            [void]$paths.Add((Resolve-Path -LiteralPath $p).Path)
        }
    }
    # Resolve Windows Terminal package exe if present
    $wtPackages = Get-ChildItem -LiteralPath "$env:ProgramFiles\WindowsApps" -Filter 'WindowsTerminal.exe' -Recurse -ErrorAction SilentlyContinue |
        Select-Object -First 3
    foreach ($wt in $wtPackages) {
        [void]$paths.Add($wt.FullName)
    }
    return @($paths | Select-Object -Unique)
}

function Get-IcaclsPrincipal {
    param([Parameter(Mandatory)][string]$UserSid)
    # icacls requires *SID form; bare S-1-5-... fails with "No mapping between account names and security IDs".
    if ($UserSid.StartsWith('*')) { return $UserSid }
    return "*$UserSid"
}

function Invoke-Icacls {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string[]]$Arguments
    )
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        # Capture native stderr without throwing NativeCommandError into the host console.
        $output = & icacls.exe @Arguments 2>&1 | ForEach-Object { "$_" }
        $code = $LASTEXITCODE
        $text = if ($null -eq $output) { '' } else { ($output -join "`n").Trim() }
        return @{ ExitCode = $code; Output = $text }
    }
    finally {
        $ErrorActionPreference = $prevEap
    }
}

function Enable-ProtectedFileAclEdit {
    <#
      System binaries (powershell.exe, cmd.exe, ...) are TrustedInstaller-owned.
      Admins get Access denied until takeown + temporary Administrators Full.
    #>
    param([Parameter(Mandatory)][string]$Path)

    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $null = & takeown.exe /F $Path /A 2>&1 | ForEach-Object { "$_" }
        $null = & icacls.exe $Path /grant 'Administrators:F' 2>&1 | ForEach-Object { "$_" }
        return $true
    }
    catch {
        Write-BlockLog "takeown/grant failed on ${Path}: $($_.Exception.Message)" 'WARN'
        return $false
    }
    finally {
        $ErrorActionPreference = $prevEap
    }
}

function Restore-TrustedInstallerOwner {
    param([Parameter(Mandatory)][string]$Path)
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $null = & icacls.exe $Path /setowner 'NT SERVICE\TrustedInstaller' 2>&1 | ForEach-Object { "$_" }
    }
    catch { }
    finally {
        $ErrorActionPreference = $prevEap
    }
}

function Set-ShellExecuteDenyAcl {
    param(
        [Parameter(Mandatory)][string]$UserSid,
        [Parameter(Mandatory)][bool]$EnableBlock
    )

    $account = Get-IcaclsPrincipal -UserSid $UserSid
    $touched = New-Object System.Collections.Generic.List[string]
    foreach ($path in (Get-ShellBinaryPaths)) {
        if (-not (Enable-ProtectedFileAclEdit -Path $path)) {
            Write-BlockLog "Skip shell ACL on $path (could not take ownership)" 'WARN'
            continue
        }

        $remove = Invoke-Icacls -Path $path -Arguments @($path, '/remove:d', $account)
        if ($EnableBlock) {
            # Deny execute/traverse so CreateProcess fails for this SID.
            $deny = Invoke-Icacls -Path $path -Arguments @($path, '/deny', "${account}:(X)")
            if ($deny.ExitCode -eq 0) {
                [void]$touched.Add($path)
                Write-BlockLog "Denied execute for $RentalUserName on $path"
            }
            else {
                Write-BlockLog "icacls deny failed on ${path}: $($deny.Output)" 'WARN'
            }
        }
        else {
            # Unblock: Access denied here usually means no deny ACE existed, or file is locked.
            if ($remove.ExitCode -eq 0 -or ($remove.Output -match 'Successfully processed 1')) {
                Write-BlockLog "Removed execute deny for $RentalUserName on $path"
            }
            elseif ($remove.Output -match 'Access is denied') {
                Write-BlockLog "Shell ACL cleanup skipped (protected/locked): $path" 'WARN'
            }
            else {
                Write-BlockLog "icacls remove on ${path}: $($remove.Output)" 'WARN'
            }
        }

        Restore-TrustedInstallerOwner -Path $path
    }
    return @($touched)
}

function Stop-RentalShellProcesses {
    $names = @(
        'cmd', 'powershell', 'powershell_ise', 'pwsh',
        'wscript', 'cscript', 'mshta', 'WindowsTerminal', 'wt',
        'bash', 'wsl', 'Taskmgr', 'regedit', 'regedt32'
    )
    try {
        $procs = Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object {
            $base = [IO.Path]::GetFileNameWithoutExtension($_.Name)
            $names -contains $_.Name.Replace('.exe', '') -or $names -contains $base
        }
        foreach ($p in @($procs)) {
            try {
                $owner = Invoke-CimMethod -InputObject $p -MethodName GetOwner -ErrorAction SilentlyContinue
                if ($owner -and ($owner.User -ieq $RentalUserName)) {
                    Write-BlockLog "Killing rental shell/tool PID=$($p.ProcessId) name=$($p.Name)"
                    Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue
                }
            }
            catch { }
        }
    }
    catch {
        Write-BlockLog "Could not enumerate shell processes: $($_.Exception.Message)" 'WARN'
    }
}

function Get-PlayniteInstallDirs {
    $dirs = New-Object System.Collections.Generic.List[string]
    $pathFileCandidates = @(
        [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\PlayNiteWatcher\PlayniteInstall.path'))
        (Join-Path $env:SystemDrive 'Playnite\PlayniteInstall.path')
        'C:\Playnite\PlayniteInstall.path'
    )

    $installDir = $null
    foreach ($pf in $pathFileCandidates) {
        try {
            if (Test-Path -LiteralPath $pf) {
                $raw = (Get-Content -LiteralPath $pf -Raw -ErrorAction SilentlyContinue).Trim()
                if ($raw -and (Test-Path -LiteralPath $raw)) {
                    $installDir = [IO.Path]::GetFullPath($raw.TrimEnd('\', '/'))
                    break
                }
            }
        }
        catch { }
    }

    foreach ($dir in @($installDir, (Join-Path $env:SystemDrive 'Playnite'), 'C:\Playnite', 'D:\Playnite', 'E:\Playnite')) {
        if ([string]::IsNullOrWhiteSpace($dir)) { continue }
        try {
            $full = [IO.Path]::GetFullPath($dir.TrimEnd('\', '/'))
            if (Test-Path -LiteralPath $full) { [void]$dirs.Add($full) }
        }
        catch { }
    }
    return @($dirs | Select-Object -Unique)
}

function Get-PlayniteExePaths {
    $paths = New-Object System.Collections.Generic.List[string]
    foreach ($dir in (Get-PlayniteInstallDirs)) {
        foreach ($name in @('Playnite.DesktopApp.exe', 'Playnite.FullscreenApp.exe')) {
            $exe = Join-Path $dir $name
            if (Test-Path -LiteralPath $exe) { [void]$paths.Add($exe) }
        }
    }
    return @($paths | Select-Object -Unique)
}

function Get-DiskLockExcludeDirs {
    <#
      Paths that must stay readable/launchable while C: create/delete is locked.
      Root Users RX is non-inheriting, so a DENY on C:\Playnite leaves nextGPU with
      no ALLOW ACE → File.Exists fails before elevate.
    #>
    $dirs = New-Object System.Collections.Generic.List[string]
    foreach ($d in (Get-PlayniteInstallDirs)) {
        [void]$dirs.Add($d)
    }

    $root = "$($env:SystemDrive)\"
    $keepTopLevelNames = @(
        'Playnite',
        'Games',
        'SteamLibrary',
        'Steam',
        'Epic Games',
        'Riot Games',
        'XboxGames',
        'Battle.net',
        'Origin',
        'Ubisoft',
        'GOG Galaxy',
        'Garena'
    )
    foreach ($name in $keepTopLevelNames) {
        $candidate = Join-Path $root $name
        if (Test-Path -LiteralPath $candidate) {
            try { [void]$dirs.Add([IO.Path]::GetFullPath($candidate)) } catch { }
        }
    }
    return @($dirs | Select-Object -Unique)
}

function Clear-DiskLockExcludeAcl {
    param(
        [Parameter(Mandatory)][string]$UserSid
    )

    $principals = New-Object System.Collections.Generic.List[string]
    [void]$principals.Add((Get-IcaclsPrincipal -UserSid $UserSid))
    if (-not [string]::IsNullOrWhiteSpace($RentalUserName)) {
        $localAccount = if (-not [string]::IsNullOrWhiteSpace($env:COMPUTERNAME)) {
            "$env:COMPUTERNAME\$RentalUserName"
        } else {
            ".\$RentalUserName"
        }
        [void]$principals.Add($localAccount)
    }
    $admin = Get-LocalUser -Name 'NextGPU-Admin' -ErrorAction SilentlyContinue
    if ($admin) {
        [void]$principals.Add((Get-IcaclsPrincipal -UserSid $admin.Sid.Value))
        [void]$principals.Add('NextGPU-Admin')
    }

    foreach ($path in (Get-DiskLockExcludeDirs)) {
        foreach ($principal in ($principals | Select-Object -Unique)) {
            $null = Invoke-Icacls -Path $path -Arguments @($path, '/remove:d', $principal)
        }
        # Ensure rental session can resolve Playnite/game paths (elevate still runs as Admin).
        $grant = Invoke-Icacls -Path $path -Arguments @($path, '/grant:r', 'Users:(OI)(CI)(RX)')
        if ($grant.ExitCode -eq 0) {
            Write-BlockLog "Excluded from disk lock (Users RX): $path"
        }
        else {
            Write-BlockLog "Excluded disk-lock path but Users RX grant failed on ${path}: $($grant.Output)" 'WARN'
        }
    }
}

function Stop-RentalAppsAndPlaynite {
    # Pipe block only stops NEW elevate requests. Already-running Playnite (often as NextGPU-Admin)
    # can still start games without the pipe. Kill them when blocking.
    $killNames = @(
        'Playnite.DesktopApp', 'Playnite.FullscreenApp', 'Playnite',
        'Garena', 'GarenaPlatform', 'steam', 'EpicGamesLauncher', 'GalaxyClient'
    )
    foreach ($n in $killNames) {
        Get-Process -Name $n -ErrorAction SilentlyContinue | ForEach-Object {
            try {
                Write-BlockLog "Stopping process name=$($_.Name) pid=$($_.Id)"
                Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
            }
            catch { }
        }
    }
}

function Set-LaunchTasksDisabled {
    param([Parameter(Mandatory)][bool]$Disable)

    $taskNames = @(
        'nextGPU-PlayniteLogon',
        'auto game launch'
    )
    foreach ($tn in $taskNames) {
        $task = Get-ScheduledTask -TaskName $tn -ErrorAction SilentlyContinue
        if (-not $task) {
            Write-BlockLog "Launch task not found (skip): $tn"
            continue
        }
        try {
            if ($Disable) {
                Disable-ScheduledTask -TaskName $tn | Out-Null
                Write-BlockLog "Disabled scheduled task: $tn"
            }
            else {
                Enable-ScheduledTask -TaskName $tn | Out-Null
                Write-BlockLog "Enabled scheduled task: $tn"
            }
        }
        catch {
            Write-BlockLog "Could not update task ${tn}: $($_.Exception.Message)" 'WARN'
        }
    }
}

function Set-PlayniteExecuteDenyAcl {
    param(
        [Parameter(Mandatory)][string]$UserSid,
        [Parameter(Mandatory)][bool]$EnableBlock
    )

    $principals = New-Object System.Collections.Generic.List[string]
    [void]$principals.Add((Get-IcaclsPrincipal -UserSid $UserSid))
    $admin = Get-LocalUser -Name 'NextGPU-Admin' -ErrorAction SilentlyContinue
    if ($admin) {
        [void]$principals.Add((Get-IcaclsPrincipal -UserSid $admin.Sid.Value))
    }

    foreach ($path in (Get-PlayniteExePaths)) {
        if (-not (Enable-ProtectedFileAclEdit -Path $path)) {
            # Playnite folder is usually writable by Admins; still try deny directly.
            Write-BlockLog "Playnite ACL edit without takeown on $path"
        }
        foreach ($principal in $principals) {
            $null = Invoke-Icacls -Path $path -Arguments @($path, '/remove:d', $principal)
            if ($EnableBlock) {
                $deny = Invoke-Icacls -Path $path -Arguments @($path, '/deny', "${principal}:(X)")
                if ($deny.ExitCode -eq 0) {
                    Write-BlockLog "Denied execute for $principal on $path"
                }
                else {
                    Write-BlockLog "Playnite deny failed on ${path}: $($deny.Output)" 'WARN'
                }
            }
        }
    }
}

function Set-SystemDriveBlockAcl {
    param(
        [Parameter(Mandatory)][string]$UserSid,
        [Parameter(Mandatory)][bool]$EnableBlock
    )

    $root = "$($env:SystemDrive)\"
    $usersRoot = Join-Path $root 'Users'
    $profilePath = Join-Path $usersRoot $RentalUserName
    $account = Get-IcaclsPrincipal -UserSid $UserSid
    $localAccount = if (-not [string]::IsNullOrWhiteSpace($env:COMPUTERNAME)) {
        "$env:COMPUTERNAME\$RentalUserName"
    } else {
        ".\$RentalUserName"
    }

    $skipNames = @(
        '$Recycle.Bin', '$WinREAgent', 'System Volume Information', 'Documents and Settings'
    )

    $excludeDirs = @(Get-DiskLockExcludeDirs)
    $excludeLookup = @{}
    foreach ($ex in $excludeDirs) {
        $excludeLookup[$ex.TrimEnd('\', '/').ToLowerInvariant()] = $true
    }

    # Every top-level folder on the system drive (plus root), except profile / Playnite / games.
    $denyTrees = New-Object System.Collections.Generic.List[string]
    [void]$denyTrees.Add($root)
    $children = @(Get-ChildItem -LiteralPath $root -Force -ErrorAction SilentlyContinue)
    foreach ($item in $children) {
        if (-not $item.PSIsContainer) { continue }
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
        if ($skipNames -contains $item.Name) { continue }
        $full = $item.FullName.TrimEnd('\', '/')
        if ($excludeLookup.ContainsKey($full.ToLowerInvariant())) {
            Write-BlockLog "Skip disk lock (Playnite/games): $full"
            continue
        }
        if ($item.Name -eq 'Users') {
            $public = Join-Path $item.FullName 'Public'
            if (Test-Path -LiteralPath $public) { [void]$denyTrees.Add($public) }
            continue
        }
        [void]$denyTrees.Add($item.FullName)
    }

    $applied = New-Object System.Collections.Generic.List[string]

    if ($EnableBlock) {
        # Close the common "New folder on C:\" hole: Users/Authenticated Users create on root.
        $null = Invoke-Icacls -Path $root -Arguments @($root, '/remove:g', 'Users')
        $null = Invoke-Icacls -Path $root -Arguments @($root, '/grant:r', 'Users:(RX)')
        $null = Invoke-Icacls -Path $root -Arguments @($root, '/remove:g', 'Authenticated Users')
        $null = Invoke-Icacls -Path $root -Arguments @($root, '/grant:r', 'Authenticated Users:(RX)')
        Write-BlockLog "Root $root locked to Users/Authenticated Users RX (no create-folder on C:\)."
    }

    foreach ($path in $denyTrees) {
        if (-not (Test-Path -LiteralPath $path)) { continue }
        if ($path -ieq $profilePath) { continue }
        $pathKey = $path.TrimEnd('\', '/').ToLowerInvariant()
        if ($excludeLookup.ContainsKey($pathKey)) { continue }

        foreach ($principal in @($account, $localAccount)) {
            $null = Invoke-Icacls -Path $path -Arguments @($path, '/remove:d', $principal)
        }

        if ($EnableBlock) {
            $perm = if ($path -eq $root) {
                # Root only — do not inherit into C:\Users\nextGPU.
                "${account}:(NP)(DE,DC,WD,AD,WA,WEA)"
            } else {
                "${account}:(OI)(CI)(DE,DC,WD,AD,WA,WEA)"
            }
            $deny = Invoke-Icacls -Path $path -Arguments @($path, '/deny', $perm)
            if ($deny.ExitCode -eq 0) {
                [void]$applied.Add($path)
                Write-BlockLog "Denied create/delete for $RentalUserName on $path"
            }
            else {
                # Fallback: machine\user name if *SID form still fails on this host.
                $perm2 = $perm.Replace($account, $localAccount)
                $deny2 = Invoke-Icacls -Path $path -Arguments @($path, '/deny', $perm2)
                if ($deny2.ExitCode -eq 0) {
                    [void]$applied.Add($path)
                    Write-BlockLog "Denied create/delete via $localAccount on $path"
                }
                else {
                    Write-BlockLog "Disk deny failed on ${path}: $($deny.Output) | fallback: $($deny2.Output)" 'WARN'
                }
            }
        }
        else {
            Write-BlockLog "Removed create/delete deny for $RentalUserName on $path"
        }
    }

    # Always strip create/delete deny from Playnite/game trees (and restore Users RX).
    # Clears leftovers from older builds that denied C:\Playnite.
    Clear-DiskLockExcludeAcl -UserSid $UserSid

    # Keep session temp / ProgramData\nextGPU / profile usable.
    foreach ($keep in @(
            (Join-Path $root 'Windows\Temp')
            (Join-Path $root 'ProgramData\nextGPU')
            $profilePath
        )) {
        if (-not (Test-Path -LiteralPath $keep)) { continue }
        foreach ($principal in @($account, $localAccount)) {
            $null = Invoke-Icacls -Path $keep -Arguments @($keep, '/remove:d', $principal)
        }
        # Break inheritance so parent deny does not flow back into profile/temp.
        if ($EnableBlock -and ($keep -ieq $profilePath -or $keep -like '*\Windows\Temp' -or $keep -like '*\ProgramData\nextGPU')) {
            $null = Invoke-Icacls -Path $keep -Arguments @($keep, '/inheritance:d')
            foreach ($principal in @($account, $localAccount)) {
                $null = Invoke-Icacls -Path $keep -Arguments @($keep, '/remove:d', $principal)
            }
            if ($keep -ieq $profilePath) {
                $null = Invoke-Icacls -Path $keep -Arguments @($keep, '/grant:r', "${localAccount}:(OI)(CI)(F)")
            }
        }
        Write-BlockLog "Kept writable: $keep"
    }

    if ($EnableBlock) {
        if ($applied.Count -gt 0) {
            Set-Content -LiteralPath $AclMarkerPath -Value ($applied -join "`n") -Encoding ASCII
            Write-BlockLog "Disk lock applied on $($applied.Count) path(s). Profile stays writable: $profilePath"
            Write-BlockLog "NOTE: Desktop/Documents/Downloads under the profile can still create files by design."
            if ($excludeDirs.Count -gt 0) {
                Write-BlockLog ("Playnite/games excluded from disk lock: " + ($excludeDirs -join '; '))
            }
        }
        else {
            Write-BlockLog 'Disk lock applied 0 paths — create on C:\ may still work. Check icacls warnings above.' 'WARN'
        }
    }
    elseif (Test-Path -LiteralPath $AclMarkerPath) {
        Remove-Item -LiteralPath $AclMarkerPath -Force -ErrorAction SilentlyContinue
    }
}

function Resolve-LogonScriptPath {
    $here = $PSScriptRoot
    foreach ($candidate in @(
            (Join-Path $here 'Apply-RentalUserBlock-Logon.ps1')
            (Join-Path (Split-Path $here -Parent) 'desktop\Apply-RentalUserBlock-Logon.ps1')
        )) {
        if (Test-Path -LiteralPath $candidate) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }
    return $null
}

function Register-BlockLogonTask {
    $logonTaskHelper = Join-Path $PSScriptRoot 'NextGpuLogonTask.ps1'
    if (-not (Test-Path -LiteralPath $logonTaskHelper)) {
        Write-BlockLog "NextGpuLogonTask.ps1 missing; skip logon task." 'WARN'
        return
    }
    . $logonTaskHelper
    $logonScript = Resolve-LogonScriptPath
    if (-not $logonScript) {
        Write-BlockLog 'Apply-RentalUserBlock-Logon.ps1 not found; skip logon task.' 'WARN'
        return
    }
    $psArgs = '-NoLogo -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" -RentalUserName "{1}"' -f `
        $logonScript, $RentalUserName
    Register-NextGpuAtLogonTask -TaskName $TaskName -Argument $psArgs -RunLevel Highest
    Write-BlockLog "Registered scheduled task: $TaskName"
}

function Unregister-BlockLogonTask {
    $existing = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    if ($existing) {
        Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
        Write-BlockLog "Unregistered scheduled task: $TaskName"
    }
}

# --- main ---
if ($Status -or (-not $Block -and -not $Unblock)) {
    if (Test-RentalUserBlocked) {
        Write-Host "BLOCKED"
        Get-Content -LiteralPath $FlagPath -ErrorAction SilentlyContinue | ForEach-Object { Write-Host $_ }
        exit 0
    }
    Write-Host "UNBLOCKED"
    exit 0
}

$sid = Get-RentalUserSid -UserName $RentalUserName
if (-not $sid) {
    Write-BlockLog "Local user '$RentalUserName' not found." 'ERROR'
    exit 1
}

if ($Block) {
    $reasonText = if ([string]::IsNullOrWhiteSpace($Reason)) { 'operator' } else { $Reason.Trim() }
    Write-BlockLog "Restricting rental user '$RentalUserName' sid=$sid (reason=$reasonText) — Playnite/games stay allowed"
    Ensure-RentalRestrictedGroup -UserName $RentalUserName
    Write-BlockFlag -BlockReason $reasonText
    Apply-PolicyToRentalProfile -EnableBlock $true
    $null = Set-ShellExecuteDenyAcl -UserSid $sid -EnableBlock $true
    Stop-RentalShellProcesses
    # Undo any older builds that disabled Playnite/tasks or denied Playnite execute.
    Set-PlayniteExecuteDenyAcl -UserSid $sid -EnableBlock $false
    Set-LaunchTasksDisabled -Disable $false
    if (-not $SkipDiskLock) {
        Set-SystemDriveBlockAcl -UserSid $sid -EnableBlock $true
    }
    if (-not $SkipScheduledTask) {
        Register-BlockLogonTask
    }
    Write-BlockLog 'Block active: shells/scripts/TaskMgr/Win+R + C: create/delete restricted. Playnite/game launches allowed.'
    Write-Host 'OK BLOCKED'
    Write-Host 'NOTE: Playnite and games can still launch. cmd/PowerShell/Task Manager/Win+R and C: create/delete are restricted.'
    exit 0
}

Write-BlockLog "Unblocking rental user '$RentalUserName' sid=$sid"
Clear-BlockFlag
Apply-PolicyToRentalProfile -EnableBlock $false
$null = Set-ShellExecuteDenyAcl -UserSid $sid -EnableBlock $false
Set-PlayniteExecuteDenyAcl -UserSid $sid -EnableBlock $false
Set-LaunchTasksDisabled -Disable $false
if (-not $SkipDiskLock) {
    Set-SystemDriveBlockAcl -UserSid $sid -EnableBlock $false
}
if (-not $SkipScheduledTask) {
    Unregister-BlockLogonTask
}
Write-BlockLog 'Block cleared: shells/scripts and C: create/delete restrictions removed.'
Write-Host 'OK UNBLOCKED'
exit 0
