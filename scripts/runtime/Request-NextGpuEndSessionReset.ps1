#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Queue EndSession user recreate for nextGPU, nextGPU-steam, NextGPU-Admin.
#>
. (Join-Path $PSScriptRoot 'NextGpuEndSessionCommon.ps1')

$users = @('nextGPU', 'nextGPU-steam', 'NextGPU-Admin')
$merged = Set-NextGpuEndSessionPendingFlag -Users $users
Write-Host ("Pending recreate: {0}" -f ($merged -join ', '))
Write-Host 'Recovery task at startup deletes/recreates listed local accounts (existing nextGPU / NextGPU-Admin path).'
Write-Host 'Steam userdata wipe: remove %ProgramData%\nextGPU and steam user profile on recreate.'
