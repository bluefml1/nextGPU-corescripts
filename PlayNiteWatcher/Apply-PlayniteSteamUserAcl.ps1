#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Apply the Playnite ACL used by nextGPU-steam.
.DESCRIPTION
  Grants NextGPUSteam Modify on the Playnite tree and denies NextGPURestricted
  Write/Delete so nextGPU cannot change the folder. Existing Users ACEs are left
  unchanged. nextGPU-steam receives Modify through membership in NextGPUSteam.
#>
param(
    [string]$InstallDir = ''
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Playnite-Common.ps1')

function Resolve-AclPlayniteDir {
    param([string]$Preferred)

    if (-not [string]::IsNullOrWhiteSpace($Preferred)) {
        return (Resolve-PlayniteInstallDir -PreferredDir $Preferred)
    }

    $saved = Join-Path $PSScriptRoot 'PlayniteInstall.path'
    if (Test-Path -LiteralPath $saved) {
        $raw = (Get-Content -LiteralPath $saved -Raw -ErrorAction SilentlyContinue)
        if (-not [string]::IsNullOrWhiteSpace($raw)) {
            return (Resolve-PlayniteInstallDir -PreferredDir $raw.Trim())
        }
    }

    if (Test-Path -LiteralPath 'C:\Playnite\Playnite.DesktopApp.exe') {
        return 'C:\Playnite'
    }

    throw 'Playnite install folder not found. Run Playnite setup first, or pass -InstallDir.'
}

$dir = Resolve-AclPlayniteDir -Preferred $InstallDir
if ([string]::IsNullOrWhiteSpace($dir) -or -not (Test-Path -LiteralPath $dir)) {
    throw "Playnite install folder not found: $dir"
}

$ok = Grant-PlayniteSteamUserAcl -InstallDir $dir
if (-not $ok) {
    Write-Host "Playnite ACL grant failed for $dir"
    exit 1
}

Write-Host "Playnite ACL applied on $dir"
icacls.exe $dir
exit 0
