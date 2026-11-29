#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Start steam.exe as nextGPU-steam (not NextGPU-Admin, not Session 0 service identity).
  Run from the interactive rental session so the Steam window lands on that desktop.
#>
param(
    [string]$SteamExe = ''
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security
. (Join-Path $PSScriptRoot 'Steam-LibraryAcl.ps1')
if (-not $SteamExe) {
    $root = Get-SteamInstallPath
    if ($root) { $SteamExe = Join-Path $root 'steam.exe' }
}
if (-not $SteamExe -or -not (Test-Path -LiteralPath $SteamExe)) { throw 'steam.exe not found' }

$store = Join-Path $env:ProgramData 'nextGPU\steam-user.cred'
if (-not (Test-Path -LiteralPath $store)) { throw 'Missing steam-user.cred. Run Install-NextGpuSteamUser.ps1 first.' }
$plain = [System.Text.Encoding]::UTF8.GetString(
    [System.Security.Cryptography.ProtectedData]::Unprotect(
        [System.IO.File]::ReadAllBytes($store), $null,
        [System.Security.Cryptography.DataProtectionScope]::LocalMachine))
$lines = $plain -split "`n"
$user = $lines[0].Trim()
$pass = ConvertTo-SecureString $lines[1].Trim() -AsPlainText -Force
$cred = New-Object System.Management.Automation.PSCredential($user, $pass)
Start-Process -FilePath $SteamExe -Credential $cred -WorkingDirectory (Split-Path $SteamExe)
Write-Host "Started $SteamExe as $user"
