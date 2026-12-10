#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
    Register nextGPU-PlayniteLogon — starts Playnite as nextGPU-steam at user logon.
.DESCRIPTION
    AtLogOn any interactive user (same as corre): principal BUILTIN\Users (Limited).
    Calls NextGPU.Launcher.exe --play-as-steam-user → NextGPUService launch-as-steam-user →
    Playnite.DesktopApp.exe --startdesktop --hidesplashscreen as nextGPU-steam.
    Also upserts elevated-helpers.json so pipe allowlist accepts Playnite Desktop
    after F-01 hardening (runAsAdmin=$false — steam-user identity).
    launchGame.ps1 still skips unless nextGPU is Active.
.EXAMPLE
    .\Register-PlayniteLogonTask.ps1
    .\Register-PlayniteLogonTask.ps1 -PlayniteInstallDir "D:\Playnite"
#>
[CmdletBinding()]
param(
    [string]$PlayniteInstallDir = '',
    [string]$TaskName = 'nextGPU-PlayniteLogon'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$watcherRoot = $PSScriptRoot
$repoRoot = Split-Path $watcherRoot -Parent
. (Join-Path $watcherRoot 'Playnite-Common.ps1')

$helper = Join-Path $repoRoot 'scripts\desktop\NextGpuLogonTask.ps1'
if (-not (Test-Path -LiteralPath $helper)) {
    throw "Logon task helper not found: $helper"
}
. $helper

$installDir = Resolve-PlayniteInstallPathFromConfig -RepoRoot $watcherRoot -OverrideDir $PlayniteInstallDir
if ([string]::IsNullOrWhiteSpace($installDir)) {
    throw "Playnite install directory not set. Pass -PlayniteInstallDir or run Setup-PlayniteSteam first (PlayniteInstall.path)."
}
$playniteExe = Get-PlayniteDesktopExe -InstallDir $installDir

# Deploy script copies for manual/debug; logon uses WinExe NextGPU.Launcher (no console).
$destDir = Join-Path $env:ProgramData 'nextGPU\scripts'
$srcPs1 = Join-Path $repoRoot 'scripts\runtime\NextGPU-PlayElevated.ps1'
$srcVbs = Join-Path $repoRoot 'scripts\runtime\NextGPU-PlayElevated.vbs'
$srcCmd = Join-Path $repoRoot 'scripts\runtime\NextGPU-PlayElevated.cmd'
if (-not (Test-Path -LiteralPath $destDir)) {
    New-Item -ItemType Directory -Path $destDir -Force | Out-Null
}
if (Test-Path -LiteralPath $srcPs1) {
    Copy-Item -LiteralPath $srcPs1 -Destination (Join-Path $destDir 'NextGPU-PlayElevated.ps1') -Force
}
if (Test-Path -LiteralPath $srcVbs) {
    Copy-Item -LiteralPath $srcVbs -Destination (Join-Path $destDir 'NextGPU-PlayElevated.vbs') -Force
}
if (Test-Path -LiteralPath $srcCmd) {
    Copy-Item -LiteralPath $srcCmd -Destination (Join-Path $destDir 'NextGPU-PlayElevated.cmd') -Force
}

$launcherExe = Join-Path $env:ProgramFiles 'NextGPU\Launcher\NextGPU.Launcher.exe'
if (-not (Test-Path -LiteralPath $launcherExe)) {
    throw "NextGPU.Launcher.exe not found: $launcherExe (install NextGPU Launcher, then re-register this task)"
}

# Grant nextGPU-steam Modify on Playnite so non-Admin UI can write library/config.
if (Get-Command Grant-PlayniteSteamUserAcl -ErrorAction SilentlyContinue) {
    $null = Grant-PlayniteSteamUserAcl -InstallDir $installDir
}

# Do not pass --wait: Playnite stays open for the session; task must exit after launch request.
$elevateArgs = @(
    '--play-as-steam-user'
    '--exe'
    ('"{0}"' -f $playniteExe)
    '--cwd'
    ('"{0}"' -f $installDir)
    '--args'
    '"--startdesktop --hidesplashscreen"'
) -join ' '

$existing = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
if ($existing) {
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
}

$action = New-ScheduledTaskAction -Execute $launcherExe -Argument $elevateArgs -WorkingDirectory $installDir
# corre-style: AtLogOn any user + BUILTIN\Users (recreate-safe; survives nextGPU SID change).
$trigger = New-ScheduledTaskTrigger -AtLogOn
$principal = Get-NextGpuLogonTaskPrincipal -RunLevel Limited -AnyInteractiveUser
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -Hidden

try {
    Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
}
catch {
    Write-Warning "Register-ScheduledTask failed for ${TaskName}: $($_.Exception.Message). Trying schtasks..."
    $tr = "`"$launcherExe`" $elevateArgs"
    $ok = $false
    foreach ($ru in @('BUILTIN\Users', 'Users')) {
        $null = schtasks.exe /Create /TN $TaskName /TR $tr /SC ONLOGON /RU $ru /RL LIMITED /F 2>&1
        if ($LASTEXITCODE -eq 0) {
            $ok = $true
            break
        }
    }
    if (-not $ok) {
        throw "Failed to register logon task $TaskName (ScheduledTasks and schtasks)."
    }
}

Enable-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue | Out-Null

# Upsert admin-owned elevated-helpers.json so nextGPU pipe clients can launch Playnite
# Desktop via launch-as-steam-user after F-01 hardening.
$helpersDir = Join-Path $env:ProgramData 'nextGPU'
$helpersPath = Join-Path $helpersDir 'elevated-helpers.json'
$playniteArgs = '--startdesktop --hidesplashscreen'
$playniteHelper = [ordered]@{
    exe        = $playniteExe
    args       = $playniteArgs
    workingDir = $installDir
    runAsAdmin = $false
}
$helpers = New-Object System.Collections.Generic.List[object]
if (Test-Path -LiteralPath $helpersPath) {
    try {
        $existing = Get-Content -LiteralPath $helpersPath -Raw -Encoding UTF8 | ConvertFrom-Json
        foreach ($h in @($existing.helpers)) {
            if ($null -eq $h -or [string]::IsNullOrWhiteSpace([string]$h.exe)) { continue }
            $sameExe = [string]::Equals([string]$h.exe, $playniteExe, [StringComparison]::OrdinalIgnoreCase)
            $sameArgs = [string]::Equals(
                ([string]$h.args).Trim(),
                $playniteArgs,
                [StringComparison]::OrdinalIgnoreCase)
            if ($sameExe -and $sameArgs) { continue }
            [void]$helpers.Add($h)
        }
    }
    catch {
        Write-Warning "Could not merge existing elevated-helpers.json: $($_.Exception.Message). Rewriting Playnite entry only."
    }
}
[void]$helpers.Add($playniteHelper)
if (-not (Test-Path -LiteralPath $helpersDir)) {
    New-Item -ItemType Directory -Path $helpersDir -Force | Out-Null
}
$helperJson = ([ordered]@{ helpers = @($helpers.ToArray()) }) | ConvertTo-Json -Depth 5
[System.IO.File]::WriteAllText($helpersPath, $helperJson, [System.Text.UTF8Encoding]::new($false))

$systemSid = New-Object Security.Principal.SecurityIdentifier('S-1-5-18')
$adminsSid = New-Object Security.Principal.SecurityIdentifier('S-1-5-32-544')
$usersSid = New-Object Security.Principal.SecurityIdentifier('S-1-5-32-545')
$helperSec = New-Object Security.AccessControl.FileSecurity
$helperSec.SetAccessRuleProtection($true, $false)
$helperSec.SetOwner($adminsSid)
foreach ($sid in @($systemSid, $adminsSid)) {
    $helperSec.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($sid, 'FullControl', 'Allow')))
}
$helperSec.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($usersSid, 'ReadAndExecute', 'Allow')))
[System.IO.File]::SetAccessControl($helpersPath, $helperSec)

Write-Host "[*] Registered scheduled task: $TaskName"
Write-Host "    Launch: $launcherExe --play-as-steam-user"
Write-Host "    Target: $playniteExe $playniteArgs"
Write-Host "    Helper allowlist: $helpersPath (admin-owned, runAsAdmin=false)"
Write-Host "    Trigger: AtLogOn any | Principal: BUILTIN\Users (Limited) → pipe launch-as-steam-user → nextGPU-steam"
Write-Host "    Requires: NextGPUService running + steam-user.cred + Playnite ACL for nextGPU-steam."
Write-Host "    Note: recreate-safe (same as corre); launchGame.ps1 still skips unless nextGPU is Active."
