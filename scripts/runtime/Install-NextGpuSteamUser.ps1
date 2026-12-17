#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Create local non-admin nextGPU-steam (no interactive logon required for renter).
#>
param(
    [string]$UserName = 'nextGPU-steam',
    [switch]$StatusOnly
)

$ErrorActionPreference = 'Stop'
$u = Get-LocalUser -Name $UserName -ErrorAction SilentlyContinue
if ($StatusOnly) {
    if ($u) { Write-Host "PASS: $UserName exists" } else { Write-Host "FAIL: $UserName missing" }
    exit 0
}
. (Join-Path $PSScriptRoot 'Steam-LibraryAcl.ps1')

if ($u) {
    $null = Ensure-NextGpuSteamAclGroup -SteamUser $UserName
    $ifeo = Join-Path $PSScriptRoot 'Register-NextGpuSteamServiceIfeo.ps1'
    if (Test-Path -LiteralPath $ifeo) {
        & $ifeo -Apply
    }
    Write-Host "$UserName already exists. Membership in $(Get-NextGpuSteamAclGroupName) is current."
    exit 0
}

$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
$bytes = New-Object byte[] 24
$rng.GetBytes($bytes)
$chars = 'abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789'
$pass = -join ($bytes | ForEach-Object { $chars[$_ % $chars.Length] })
$sec = ConvertTo-SecureString $pass -AsPlainText -Force
New-LocalUser -Name $UserName -Password $sec -PasswordNeverExpires -UserMayNotChangePassword -AccountNeverExpires |
    Out-Null
Add-Type -AssemblyName System.Security
$storeDir = Join-Path $env:ProgramData 'nextGPU'
New-Item -ItemType Directory -Force -Path $storeDir | Out-Null
$store = Join-Path $storeDir 'steam-user.cred'
$plain = "{0}`n{1}" -f $UserName, $pass
$prot = [System.Security.Cryptography.ProtectedData]::Protect(
    [System.Text.Encoding]::UTF8.GetBytes($plain), $null,
    [System.Security.Cryptography.DataProtectionScope]::LocalMachine)
[System.IO.File]::WriteAllBytes($store, $prot)
# Not in Administrators
try { Remove-LocalGroupMember -Group 'Administrators' -Member $UserName -ErrorAction SilentlyContinue } catch { }
try { Remove-LocalGroupMember -Group 'NextGPURestricted' -Member $UserName -ErrorAction SilentlyContinue } catch { }
$null = Ensure-NextGpuSteamAclGroup -SteamUser $UserName
$ifeo = Join-Path $PSScriptRoot 'Register-NextGpuSteamServiceIfeo.ps1'
if (Test-Path -LiteralPath $ifeo) {
    & $ifeo -Apply
}
Write-Host "Created $UserName and added it to $(Get-NextGpuSteamAclGroupName) (password not printed; service uses token, not this password for Steam UI)."
