#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  C2: Generate a random NextGPU-Admin password per host and store via NextGPU-AdminCredential.ps1 (DPAPI).
#>
param(
    [switch]$Rotate,
    [string]$AdminUser = 'NextGPU-Admin'
)

$ErrorActionPreference = 'Stop'

$credScript = Join-Path (Split-Path $PSScriptRoot -Parent) 'provisioning\NextGPU-AdminCredential.ps1'
if (-not (Test-Path -LiteralPath $credScript)) {
    throw "NextGPU-AdminCredential.ps1 not found: $credScript"
}
. $credScript

function New-RandomPassword([int]$Length = 32) {
    $chars = 'abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789!@#$%^&*'
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $bytes = New-Object byte[] $Length
    $rng.GetBytes($bytes)
    -join ($bytes | ForEach-Object { $chars[$_ % $chars.Length] })
}

if ((Test-NextGpuAdminCredentialExists) -and -not $Rotate) {
    Write-Host 'admincred.dat already present. Pass -Rotate to replace.'
    Set-NextGpuAdminCredFileAcl -Silent | Out-Null
    exit 0
}

$pass = New-RandomPassword 32
$sec = ConvertTo-SecureString $pass -AsPlainText -Force
Set-NextGpuAdminCredential -Password $sec

try {
    $null = Get-LocalUser -Name $AdminUser -ErrorAction Stop
    Set-LocalUser -Name $AdminUser -Password $sec
    Write-Host "Updated local account password: $AdminUser"
}
catch {
    Write-Warning "Local user $AdminUser not found or password not set: $($_.Exception.Message)"
}

Write-Host 'Per-host Admin secret stored (DPAPI LocalMachine). Password not printed.'
