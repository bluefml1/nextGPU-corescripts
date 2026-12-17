#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Deny NextGPUSteam from adding a Steam library or a new game folder.
  Disk deny for nextGPU is a separate step: Set-NextGpuRenterDiskDeny.ps1.
  Existing Steam folder permissions are left unchanged.
#>
param(
    [string]$SteamUser = 'nextGPU-steam',
    [string]$Renter = 'nextGPU',
    [string]$RenterGroup = 'NextGPURestricted',
    # Operator re-apply of the new-library and new-game denies.
    [switch]$UpdateNewGames
)

. (Join-Path $PSScriptRoot 'Steam-LibraryAcl.ps1')

if (-not (Get-LocalUser -Name $SteamUser -ErrorAction SilentlyContinue)) {
    throw "User $SteamUser missing. Run Install-NextGpuSteamUser.ps1 first."
}

$steamAclGroup = Ensure-NextGpuSteamAclGroup -SteamUser $SteamUser
Write-Host "Steam ACL principal is group $steamAclGroup (member $SteamUser). Group SID stays valid after $SteamUser is recreated."

# Ensure renter group exists and contains $Renter so DENY ACEs survive user delete/recreate (new SID).
if (-not (Get-LocalGroup -Name $RenterGroup -ErrorAction SilentlyContinue)) {
    New-LocalGroup -Name $RenterGroup -Description 'nextGPU rental restricted access' | Out-Null
}
if (Get-LocalUser -Name $Renter -ErrorAction SilentlyContinue) {
    $isMember = Get-LocalGroupMember -Group $RenterGroup -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match "(^|\\)$([regex]::Escape($Renter))$" }
    if (-not $isMember) {
        Add-LocalGroupMember -Group $RenterGroup -Member $Renter -ErrorAction SilentlyContinue
    }
}

$roots = @(Resolve-SteamLibraryRoots)
if ($roots.Count -eq 0) { throw 'No Steam library roots found.' }

$steamInstall = Get-SteamInstallPath
if ($steamInstall) {
    if (-not (Grant-SteamClientSteamUserAcl -SteamInstallPath $steamInstall -SteamUser $SteamUser)) {
        Write-Host "WARN: Steam client ACL for $SteamUser did not fully apply on $steamInstall"
    }
}
else {
    Write-Host 'WARN: Steam install path not found; skipping Steam client ACL.'
}

foreach ($root in $roots) {
    Write-Host "Library $root"
    if (-not (Grant-SteamLibrarySteamUserAcl -LibraryRoot $root -SteamUser $SteamUser)) {
        Write-Host "WARN: Steam library ACL for $SteamUser did not fully apply on $root"
    }
}

if ($UpdateNewGames) {
    Write-Host 'Steam library and new-game denies updated.'
    exit 0
}

Write-Host 'Steam library ACL applied. Disk deny for nextGPU is a separate step.'
