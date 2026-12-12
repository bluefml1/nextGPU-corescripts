#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Sunshine session hooks aligned with SECURITY-HARDENING-DECISIONS.md.

.DESCRIPTION
  StartSession  — ensure nextGPU-steam, profile isolation, pre-session verify gate
  EndSession    — clear session AppID, wipe Steam userdata, recreate nextGPU-steam, re-arm isolation
  LaunchBind    — bind session-appid.txt to the Sunshine AppID for this rental launch
#>
param(
    [Parameter(Mandatory)]
    [ValidateSet('StartSession', 'EndSession', 'LaunchBind')]
    [string]$Phase,

    [int]$SunshineAppId = 0,

    [string]$SteamUser = 'nextGPU-steam',

    [string]$Renter = 'nextGPU',

    # Soft-fail for Sunshine prep DO (stream may still start)
    [switch]$SoftFail
)

$ErrorActionPreference = 'Continue'
$runtime = $PSScriptRoot
$logDir = Join-Path $env:ProgramData 'nextGPU\logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$log = Join-Path $logDir 'sunshine-security-hooks.log'

function Write-HookLog([string]$Message) {
    $line = '[{0}] {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Message
    try { Add-Content -LiteralPath $log -Value $line -Encoding UTF8 } catch { }
    Write-Host $line
}

function Invoke-RuntimeScript {
    param(
        [Parameter(Mandatory)][string]$RelativeName,
        [string[]]$ArgumentList = @()
    )
    $path = Join-Path $runtime $RelativeName
    if (-not (Test-Path -LiteralPath $path)) {
        Write-HookLog "WARN: missing $path"
        return 1
    }
    $ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $parts = @('-NoLogo', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $path) + $ArgumentList
    $p = Start-Process -FilePath $ps -ArgumentList ($parts -join ' ') -Wait -PassThru -WindowStyle Hidden
    if ($null -eq $p -or $null -eq $p.ExitCode) { return 0 }
    return [int]$p.ExitCode
}

function Clear-SessionAppId {
    $code = Invoke-RuntimeScript -RelativeName 'Set-NextGpuSessionAppId.ps1' -ArgumentList @('-Clear')
    if ($code -ne 0) {
        $path = Join-Path $env:ProgramData 'nextGPU\session-appid.txt'
        New-Item -ItemType Directory -Force -Path (Split-Path $path) | Out-Null
        Set-Content -LiteralPath $path -Value 'off' -Encoding ASCII -Force
        Write-HookLog 'session-appid.txt set to off (fallback)'
    }
    else {
        Write-HookLog 'session-appid cleared via Set-NextGpuSessionAppId.ps1'
    }
}

function Set-SessionAppId([int]$AppId) {
    if ($AppId -le 0) {
        Clear-SessionAppId
        return
    }
    $code = Invoke-RuntimeScript -RelativeName 'Set-NextGpuSessionAppId.ps1' -ArgumentList @('-AppId', "$AppId")
    if ($code -ne 0) {
        $path = Join-Path $env:ProgramData 'nextGPU\session-appid.txt'
        New-Item -ItemType Directory -Force -Path (Split-Path $path) | Out-Null
        Set-Content -LiteralPath $path -Value "$AppId" -Encoding ASCII -Force
        Write-HookLog "session-appid bound to $AppId (fallback)"
    }
    else {
        Write-HookLog "session-appid bound to $AppId via Set-NextGpuSessionAppId.ps1"
    }
}

function Clear-SteamUserdataBestEffort {
    . (Join-Path $runtime 'Steam-LibraryAcl.ps1') -ErrorAction SilentlyContinue
    $roots = @()
    try {
        if (Get-Command Resolve-SteamLibraryRoots -ErrorAction SilentlyContinue) {
            $roots = @(Resolve-SteamLibraryRoots)
        }
    }
    catch { }
    $install = $null
    try {
        if (Get-Command Get-SteamInstallPath -ErrorAction SilentlyContinue) {
            $install = Get-SteamInstallPath
        }
    }
    catch { }
    if ($install) { $roots = @($install) + $roots }

    foreach ($root in ($roots | Select-Object -Unique)) {
        if (-not $root) { continue }
        foreach ($rel in @('userdata', 'config\loginusers.vdf', 'config\config.vdf')) {
            $p = Join-Path $root $rel
            if (-not (Test-Path -LiteralPath $p)) { continue }
            try {
                if (Test-Path -LiteralPath $p -PathType Container) {
                    Remove-Item -LiteralPath $p -Recurse -Force -ErrorAction Stop
                }
                else {
                    Remove-Item -LiteralPath $p -Force -ErrorAction Stop
                }
                Write-HookLog "Wiped Steam path: $p"
            }
            catch {
                Write-HookLog ("WARN wipe $p : {0}" -f $_.Exception.Message)
            }
        }
    }
}

function Reset-NextGpuSteamUser {
    param([string]$UserName)

    # Stop Steam processes owned by steam user (best-effort)
    try {
        Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object {
            $_.Name -match '(?i)^steam'
        } | ForEach-Object {
            try {
                $owner = Invoke-CimMethod -InputObject $_ -MethodName GetOwner -ErrorAction SilentlyContinue
                if ($owner -and ($owner.User -ieq $UserName)) {
                    Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue
                    Write-HookLog "Stopped $($_.Name) PID=$($_.ProcessId) ($UserName)"
                }
            }
            catch { }
        }
    }
    catch { }

    # Profile + account (same no-.000 caution as EndSession rental reset)
    $prof = Join-Path $env:SystemDrive "Users\$UserName"
    if (Test-Path -LiteralPath $prof) {
        try {
            # Attempt unload via CIM delete profile if present
            Get-CimInstance -ClassName Win32_UserProfile -ErrorAction SilentlyContinue |
                Where-Object { $_.LocalPath -and ($_.LocalPath -ieq $prof) } |
                ForEach-Object {
                    try { Remove-CimInstance -InputObject $_ -ErrorAction SilentlyContinue } catch { }
                }
        }
        catch { }
        try {
            if (Test-Path -LiteralPath $prof) {
                Remove-Item -LiteralPath $prof -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
        catch {
            Write-HookLog ("WARN profile remove ${UserName}: {0}" -f $_.Exception.Message)
        }
    }

    $existing = Get-LocalUser -Name $UserName -ErrorAction SilentlyContinue
    if ($existing) {
        try {
            Remove-LocalUser -Name $UserName -ErrorAction Stop
            Write-HookLog "Deleted local user $UserName"
        }
        catch {
            Write-HookLog ("WARN delete ${UserName}: {0}" -f $_.Exception.Message)
            return $false
        }
    }

    $code = Invoke-RuntimeScript -RelativeName 'Install-NextGpuSteamUser.ps1' -ArgumentList @()
    if ($code -ne 0) {
        Write-HookLog "Install-NextGpuSteamUser exit=$code"
        return $false
    }
    Write-HookLog "Recreated $UserName via Install-NextGpuSteamUser.ps1"

    # ACL is granted to NextGPUSteam. The group SID stays the same after recreation.
    # Add the new account back to the group so it receives those rights at the next logon.
    try {
        . (Join-Path $runtime 'Steam-LibraryAcl.ps1')
        $aclGroup = Ensure-NextGpuSteamAclGroup -SteamUser $UserName
        Write-HookLog "Ensured $UserName membership in $aclGroup"
    }
    catch {
        Write-HookLog ("WARN ensure $UserName group membership: {0}" -f $_.Exception.Message)
        $aclGroup = 'NextGPUSteam'
    }

    $install = $null
    try { $install = Get-SteamInstallPath } catch { }
    $steamGroupAclReady = $false
    if ($install -and (Get-Command Test-NextGpuSteamGroupAclPresent -ErrorAction SilentlyContinue)) {
        $steamGroupAclReady = Test-NextGpuSteamGroupAclPresent -Path $install
    }

    if ($steamGroupAclReady) {
        Write-HookLog "Steam library ACL already bound to $aclGroup; $UserName receives it through group membership"
    }
    else {
        $steamAclCode = Invoke-RuntimeScript -RelativeName 'Grant-SteamLibrarySteamUserAcl.ps1' -ArgumentList @('-IncludeAdmin', '-SteamUser', $UserName)
        Write-HookLog "Applied Steam library ACL for group $aclGroup (exit=$steamAclCode)"
    }

    try {
        $repoRoot = Split-Path (Split-Path $runtime -Parent) -Parent
        $playniteCommon = Join-Path $repoRoot 'PlayNiteWatcher\Playnite-Common.ps1'
        if (Test-Path -LiteralPath $playniteCommon) {
            . $playniteCommon
            $playniteDir = $null
            if (Get-Command Find-PlayniteInstallDirectory -ErrorAction SilentlyContinue) {
                $playniteDir = Find-PlayniteInstallDirectory
            }
            if ([string]::IsNullOrWhiteSpace($playniteDir) -and (Test-Path -LiteralPath 'C:\Playnite\Playnite.DesktopApp.exe')) {
                $playniteDir = 'C:\Playnite'
            }
            if (-not [string]::IsNullOrWhiteSpace($playniteDir) -and (Get-Command Grant-PlayniteSteamUserAcl -ErrorAction SilentlyContinue)) {
                $playniteGroupAclReady = $false
                if (Get-Command Test-NextGpuSteamGroupAclPresent -ErrorAction SilentlyContinue) {
                    $playniteGroupAclReady = Test-NextGpuSteamGroupAclPresent -Path $playniteDir
                }
                if ($playniteGroupAclReady) {
                    Write-HookLog "Playnite ACL already bound to $aclGroup on '$playniteDir'"
                }
                else {
                    $aclOk = Grant-PlayniteSteamUserAcl -InstallDir $playniteDir -SteamUser $UserName
                    Write-HookLog "Applied Playnite ACL for group $aclGroup on '$playniteDir' (ok=$aclOk)"
                }
            }
        }
    }
    catch {
        Write-HookLog ("WARN Playnite ACL for ${UserName}: {0}" -f $_.Exception.Message)
    }

    try {
        $iso = Join-Path $runtime 'Set-NextGpuProfileIsolation.ps1'
        if (Test-Path -LiteralPath $iso) {
            $isoCode = Invoke-RuntimeScript -RelativeName 'Set-NextGpuProfileIsolation.ps1' -ArgumentList @('-SteamUser', $UserName)
            Write-HookLog "Re-applied profile isolation for $UserName (exit=$isoCode)"
        }
    }
    catch {
        Write-HookLog ("WARN profile isolation for ${UserName}: {0}" -f $_.Exception.Message)
    }

    return $true
}

Write-HookLog "=== Sunshine security hook Phase=$Phase ==="

switch ($Phase) {
    'LaunchBind' {
        Set-SessionAppId -AppId $SunshineAppId
        exit 0
    }

    'StartSession' {
        $failed = $false

        # Ensure steam user exists (create if missing; keep if present)
        $code = Invoke-RuntimeScript -RelativeName 'Install-NextGpuSteamUser.ps1'
        if ($code -ne 0) {
            Write-HookLog "WARN: Install-NextGpuSteamUser exit=$code"
            $failed = $true
        }

        # Pre-session verify gate — fail ⇒ do not admit (unless SoftFail)
        $verify = Join-Path $runtime 'Invoke-PreSessionVerify.ps1'
        if (Test-Path -LiteralPath $verify) {
            $vCode = Invoke-RuntimeScript -RelativeName 'Invoke-PreSessionVerify.ps1'
            if ($vCode -ne 0) {
                Write-HookLog "Pre-session verify FAILED exit=$vCode"
                if ($SoftFail) {
                    Write-HookLog 'SoftFail: continuing despite verify failure'
                    exit 0
                }
                exit 1
            }
            Write-HookLog 'Pre-session verify PASS'
        }
        else {
            Write-HookLog 'WARN: Invoke-PreSessionVerify.ps1 missing'
        }

        if ($failed -and -not $SoftFail) { exit 1 }
        exit 0
    }

    'EndSession' {
        Clear-SessionAppId
        Clear-SteamUserdataBestEffort
        $ok = Reset-NextGpuSteamUser -UserName $SteamUser
        if (-not $ok) {
            Write-HookLog 'EndSession steam-user reset incomplete (pending recovery may finish)'
            if ($SoftFail) { exit 0 }
            exit 1
        }
        Write-HookLog 'EndSession security hygiene done (session-appid clear, userdata wipe, steam user recreate, isolation)'
        exit 0
    }
}
