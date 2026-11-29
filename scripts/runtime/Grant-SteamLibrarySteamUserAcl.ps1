#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Grant nextGPU-steam Modify on approved Steam library dirs; deny nextGPU write; keep deny-create on common.
  Also grants NextGPU-Admin Full on approved dirs (existing model) when -IncludeAdmin.
#>
param(
    [string]$SteamUser = 'nextGPU-steam',
    [string]$Renter = 'nextGPU',
    [string]$AdminUser = 'NextGPU-Admin',
    [switch]$IncludeAdmin
)

. (Join-Path $PSScriptRoot 'Steam-LibraryAcl.ps1')

if (-not (Get-LocalUser -Name $SteamUser -ErrorAction SilentlyContinue)) {
    throw "User $SteamUser missing. Run Install-NextGpuSteamUser.ps1 first."
}

$roots = @(Resolve-SteamLibraryRoots)
if ($roots.Count -eq 0) { throw 'No Steam library roots found.' }

foreach ($root in $roots) {
    $steamApps = Join-Path $root 'steamapps'
    $common = Join-Path $steamApps 'common'
    $games = @(Get-SteamApprovedGameDirs -LibraryRoot $root)
    Write-Host "Library $root ($($games.Count) game dirs)"

    if (Test-Path $common) {
        & icacls $common /deny "${SteamUser}:(AD)" /deny "${SteamUser}:(WD)" | Out-Host
        & icacls $common /deny "${Renter}:(OI)(CI)(W,M,D,DC)" | Out-Host
    }
    foreach ($g in $games) {
        & icacls $g /grant:r "${SteamUser}:(OI)(CI)M" | Out-Host
        & icacls $g /deny "${Renter}:(OI)(CI)(W,M,D)" | Out-Host
        if ($IncludeAdmin) {
            & icacls $g /grant:r "${AdminUser}:(OI)(CI)F" | Out-Host
        }
    }
    foreach ($sub in @('downloading', 'temp', 'workshop')) {
        $p = Join-Path $steamApps $sub
        if (Test-Path $p) {
            & icacls $p /grant:r "${SteamUser}:(OI)(CI)M" | Out-Host
        }
    }
}
Write-Host 'Steam user library ACL applied.'
