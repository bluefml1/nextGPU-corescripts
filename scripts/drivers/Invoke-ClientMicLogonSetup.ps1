#Requires -Version 5.1
<#
.SYNOPSIS
  Host run registers nextGPU-ClientMicLogon. nextGPU logon sets the default recording device.

.DESCRIPTION
  Run from the host as NextGPU-Authority (Administrator). That registers the logon task.
  The microphone change is not applied in the Authority session.
  At nextGPU logon the task runs this script again and applies Set-ClientMicDefaultRecording.ps1:
  default capture = Steam Streaming Microphone, shared format 2 ch / 32-bit / 48000 Hz.
  Retries because the Steam audio endpoint can appear a few seconds after logon.
  A missing microphone is logged and returns a non-zero exit code. It does not block logon.
#>
[CmdletBinding()]
param(
    [string]$RentalUserName = 'nextGPU',
    [int]$Attempts = 6,
    [int]$DelaySeconds = 5
)

$ErrorActionPreference = 'Continue'

function Write-ClientMicLogonLog {
    param([string]$Message)
    $stamp = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
    $line = "[$stamp] $Message"
    Write-Host $line
    $dirs = @(
        (Join-Path $env:ProgramData 'nextGPU\logs')
    )
    $repoLogs = Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'logs'
    $dirs += $repoLogs
    foreach ($dir in $dirs) {
        try {
            if (-not (Test-Path -LiteralPath $dir)) {
                New-Item -ItemType Directory -Path $dir -Force | Out-Null
            }
            Add-Content -LiteralPath (Join-Path $dir 'client-mic-logon.log') -Value $line -ErrorAction Stop
        }
        catch { }
    }
}

function Test-ClientMicHostAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

$current = $env:USERNAME
if ($current -and ($current -ine $RentalUserName)) {
    # Host setup runs as NextGPU-Authority or Admin. Register the task here.
    # The default recording device is per nextGPU session, so apply only after that logon.
    if (-not (Test-ClientMicHostAdministrator)) {
        Write-ClientMicLogonLog "FAIL: host setup user is $current. Run this script as Administrator on the host. It registers nextGPU-ClientMicLogon, and the microphone is applied after $RentalUserName logs on."
        exit 1
    }

    $register = Join-Path (Split-Path $PSScriptRoot -Parent) 'tasks\Register-ClientMicLogonTask.ps1'
    if (-not (Test-Path -LiteralPath $register)) {
        Write-ClientMicLogonLog "FAIL: register script not found: $register"
        exit 1
    }

    Write-ClientMicLogonLog "Host setup as $current. Registering nextGPU-ClientMicLogon. Microphone applies 10s after $RentalUserName logon."
    try {
        & $register -RentalUserName $RentalUserName
    }
    catch {
        Write-ClientMicLogonLog "FAIL: could not register nextGPU-ClientMicLogon: $($_.Exception.Message)"
        exit 1
    }

    $task = Get-ScheduledTask -TaskName 'nextGPU-ClientMicLogon' -ErrorAction SilentlyContinue
    if (-not $task) {
        Write-ClientMicLogonLog 'FAIL: nextGPU-ClientMicLogon is still not registered.'
        exit 1
    }

    Write-ClientMicLogonLog "OK: nextGPU-ClientMicLogon registered. State=$($task.State). Applies after $RentalUserName logon."
    exit 0
}

$setup = Join-Path $PSScriptRoot 'Set-ClientMicDefaultRecording.ps1'
if (-not (Test-Path -LiteralPath $setup)) {
    Write-ClientMicLogonLog "FAIL: setup script not found: $setup"
    exit 1
}

$attempts = [Math]::Max(1, $Attempts)
$delay = [Math]::Max(0, $DelaySeconds)
$lastCode = 1
for ($i = 1; $i -le $attempts; $i++) {
    Write-ClientMicLogonLog "Attempt $i/$attempts : set Steam Streaming Microphone as default recording."
    $output = & powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $setup 2>&1
    $lastCode = $LASTEXITCODE
    foreach ($row in @($output)) {
        if ($null -ne $row -and "$row".Trim().Length -gt 0) {
            Write-ClientMicLogonLog ("  {0}" -f "$row".Trim())
        }
    }
    if ($lastCode -eq 0) {
        Write-ClientMicLogonLog 'OK: default recording is Steam Streaming Microphone.'
        exit 0
    }
    if ($i -lt $attempts -and $delay -gt 0) {
        Start-Sleep -Seconds $delay
    }
}

Write-ClientMicLogonLog "FAIL: Steam Streaming Microphone was not set after $attempts attempt(s). Last exit $lastCode."
exit 1
