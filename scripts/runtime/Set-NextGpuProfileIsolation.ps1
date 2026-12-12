#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Deny nextGPU-steam on C:\Users\nextGPU and nextGPU on nextGPU-steam profile (password-agnostic).
#>
param(
    [string]$Renter = 'nextGPU',
    [string]$SteamUser = 'nextGPU-steam'
)

function Deny-Traverse {
    param([string]$Path, [string]$Principal)
    if (-not (Test-Path -LiteralPath $Path)) { Write-Host "Skip missing $Path"; return }
    $user = Get-LocalUser -Name $Principal -ErrorAction SilentlyContinue
    $group = Get-LocalGroup -Name $Principal -ErrorAction SilentlyContinue
    if (-not $user -and -not $group) { Write-Host "Skip principal $Principal"; return }
    & icacls $Path /deny "${Principal}:(OI)(CI)(F)" | Out-Host
    Write-Host "Denied $Principal on $Path"
}

$aclLib = Join-Path $PSScriptRoot 'Steam-LibraryAcl.ps1'
if (Test-Path -LiteralPath $aclLib) {
    . $aclLib
    $steamGroup = Ensure-NextGpuSteamAclGroup -SteamUser $SteamUser
}
else {
    $steamGroup = 'NextGPUSteam'
}

$usersRoot = Join-Path $env:SystemDrive 'Users'
Deny-Traverse -Path (Join-Path $usersRoot $Renter) -Principal $steamGroup
Deny-Traverse -Path (Join-Path $usersRoot $SteamUser) -Principal $Renter
Write-Host 'Profile isolation applied.'
