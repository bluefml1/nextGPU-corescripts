#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  PowerShell Constrained Language Mode for nextGPU only (user hive __PSLockdownPolicy=4).
  Never touches NextGPU-Authority / NextGPU-Admin / Administrator.
#>
param(
    [ValidateSet('nextGPU')]
    [string]$UserName = 'nextGPU',
    [switch]$Disable
)

$ErrorActionPreference = 'Stop'
if ($UserName -ne 'nextGPU') {
    throw "CLM is only allowed for nextGPU (refused: $UserName)."
}

$profile = Join-Path $env:SystemDrive "Users\$UserName\NTUSER.DAT"
if (-not (Test-Path -LiteralPath $profile)) { throw "Profile hive missing: $profile (user must have logged on once)" }

$hive = 'HKU\NextGpuClm'
& reg.exe unload $hive 2>$null | Out-Null
& reg.exe load $hive $profile | Out-Host
if ($LASTEXITCODE -ne 0) { throw "reg load failed for $profile (user may be logged on)" }

try {
    $envKey = "$hive\Environment"
    & reg.exe add $envKey /f | Out-Null
    if ($Disable) {
        & reg.exe delete $envKey /v __PSLockdownPolicy /f | Out-Host
        Write-Host "Removed __PSLockdownPolicy for $UserName"
    }
    else {
        & reg.exe add $envKey /v __PSLockdownPolicy /t REG_SZ /d 4 /f | Out-Host
        Write-Host "CLM enabled for $UserName (__PSLockdownPolicy=4). NextGPU-Authority / Admin / SYSTEM unchanged."
    }
}
finally {
    & reg.exe unload $hive | Out-Host
}
