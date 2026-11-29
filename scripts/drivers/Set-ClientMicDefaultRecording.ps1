#Requires -Version 5.1
[CmdletBinding()]
param(
    [switch]$Restore,
    # Opt-in only: force CABLE Output (VB-Cable). Default path is Steam VAC only.
    [switch]$PreferVbCable
)

$ErrorActionPreference = 'Continue'
. (Join-Path $PSScriptRoot 'ClientMicAudio.ps1')

if ($Restore) {
    $r = Restore-DefaultRecordingState
    Write-Host $r.Message
    exit $(if ($r.Ok) { 0 } else { 1 })
}

$prev = Get-CurrentDefaultCaptureEndpointId
if ($prev) {
    Save-DefaultRecordingState -PreviousEndpointId $prev
}

$steam = Find-SteamStreamingMicDevices -AllStates
$vb = Find-VbCableDevices

if (Test-IsRemoteDesktopSession) {
    Write-Host "Remote/RDP session detected — Steam VAC matching uses DeviceDesc + relaxed UNPLUGGED state." -ForegroundColor DarkGray
}

function Set-VbCableDefaultCapture {
    param([string]$DetailPrefix = '')
    $set = Set-DefaultRecordingDeviceByName -NameNeedle $script:VbCableCaptureNeedle
    if (-not $set.Ok) {
        $set = Set-DefaultRecordingDeviceByName -NameNeedle 'VB-Audio'
    }
    if ($set.Ok) {
        $detail = if ($DetailPrefix) { "$DetailPrefix; $($set.Message)" } else { $set.Message }
        Save-ClientMicSinkPreference -Sink 'vb-cable' -Detail $detail
        Write-Host "[WARN] Client mic sink preference = vb-cable."
    }
    Write-Host $set.Message
    return $set
}

# Explicit operator override only.
if ($PreferVbCable) {
    if ($vb.HasCapture) {
        $set = Set-VbCableDefaultCapture -DetailPrefix 'PreferVbCable'
        exit $(if ($set.Ok) { 0 } else { 1 })
    }
    Write-Host "PreferVbCable set but CABLE Output not found. Install VB-CABLE (Install-VAD-Fallback.ps1)."
    exit 1
}

# Default: Steam VAC only (not VB-Cable).
if ($steam.HasCapture -or $steam.HasCaptureAny) {
    $null = Enable-SteamStreamingMicHardware
    $set = Set-DefaultRecordingDeviceByName -NameNeedle $script:SteamMicCaptureNeedle
    if ($set.Ok) {
        Save-ClientMicSinkPreference -Sink 'steam-mic' -Detail $set.Message
        $fmt = Set-SteamVacSharedAudioFormat
        if ($fmt.Ok) {
            Write-Host "[OK] $($fmt.Message)" -ForegroundColor Green
        } else {
            Write-Host "[WARN] Steam VAC format: $($fmt.Message)" -ForegroundColor Yellow
            foreach ($m in @($fmt.Messages)) { Write-Host "  $m" -ForegroundColor DarkGray }
        }
    }
    Write-Host $set.Message
    exit $(if ($set.Ok) { 0 } else { 1 })
}

Write-Host "No Steam Streaming Microphone VAC found. Use Install-SteamStreamingMic.ps1 (VB-Cable is not set by default)."
exit 1
