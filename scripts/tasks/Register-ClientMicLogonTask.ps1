#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Register nextGPU-ClientMicLogon — at nextGPU logon, set Steam Streaming Microphone as default recording.
#>
[CmdletBinding()]
param(
    [string]$SetupScriptPath = '',
    [string]$TaskName = 'nextGPU-ClientMicLogon',
    [string]$RentalUserName = 'nextGPU'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($SetupScriptPath)) {
    $SetupScriptPath = Join-Path (Split-Path $PSScriptRoot -Parent) 'drivers\Invoke-ClientMicLogonSetup.ps1'
}
if (-not (Test-Path -LiteralPath $SetupScriptPath)) {
    throw "Client mic logon script not found: $SetupScriptPath"
}

$helper = Join-Path (Split-Path $PSScriptRoot -Parent) 'desktop\NextGpuLogonTask.ps1'
if (-not (Test-Path -LiteralPath $helper)) {
    throw "Logon task helper not found: $helper"
}
. $helper

$existing = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
if ($existing) {
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
}

$psExe = (Get-Command powershell.exe -ErrorAction Stop).Source
$psArgs = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" -RentalUserName "{1}"' -f $SetupScriptPath, $RentalUserName
$action = New-ScheduledTaskAction -Execute $psExe -Argument $psArgs
$trigger = New-NextGpuRentalLogonTrigger -RentalUserName $RentalUserName
$trigger.Delay = 'PT10S'
$principal = Get-NextGpuLogonTaskPrincipal -RunLevel Limited -RentalUserName $RentalUserName
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable `
    -ExecutionTimeLimit (New-TimeSpan -Minutes 3) -MultipleInstances IgnoreNew

Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
Enable-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue | Out-Null

Write-Host "[*] Registered scheduled task: $TaskName"
Write-Host "    Trigger:   At logon of $RentalUserName, delay 10s"
Write-Host "    Principal: $RentalUserName (Limited)"
Write-Host "    Script:    $SetupScriptPath"
Write-Host "    Sets default recording to Steam Streaming Microphone and 2 ch / 32-bit / 48000 Hz."
