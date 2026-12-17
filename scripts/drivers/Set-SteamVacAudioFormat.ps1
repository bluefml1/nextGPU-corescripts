#Requires -Version 5.1
<#
.SYNOPSIS
  Set Steam Streaming Microphone VAC shared format to 2 ch / 32-bit / 48000 Hz (Studio Quality).

.DESCRIPTION
  Targets only Speakers (Steam Streaming Microphone) + Microphone (Steam Streaming Microphone).
  Does not change VB-Cable or Steam Streaming Speakers (game audio).
  Safe to run under RDP; enables endpoints that show UNPLUGGED in the remote session.
#>
[CmdletBinding()]
param(
    [int]$SampleRate = 48000,
    [int]$Channels = 2,
    [int]$BitsPerSample = 32,
    # Also set default recording device to Steam VAC (not VB-Cable).
    [switch]$SetAsDefaultRecording
)

$ErrorActionPreference = 'Continue'
. (Join-Path $PSScriptRoot 'ClientMicAudio.ps1')

Write-Host "Setting Steam VAC shared format: ${Channels} ch / ${BitsPerSample}-bit / ${SampleRate} Hz (VAC only, not VB-Cable)..." -ForegroundColor Cyan
if (Test-IsRemoteDesktopSession) {
    Write-Host "  Remote/RDP session detected — treating Steam VAC endpoints as usable even if UNPLUGGED here." -ForegroundColor DarkGray
}

$fmt = Set-SteamVacSharedAudioFormat -SampleRate $SampleRate -Channels $Channels -BitsPerSample $BitsPerSample
foreach ($m in @($fmt.Messages)) {
    Write-Host "  $m" -ForegroundColor DarkGray
}
if ($fmt.Ok) {
    Write-Host "[OK] $($fmt.Message)" -ForegroundColor Green
} else {
    Write-Host "[FAIL] $($fmt.Message)" -ForegroundColor Red
}

if ($SetAsDefaultRecording) {
    $prev = Get-CurrentDefaultCaptureEndpointId
    if ($prev) { Save-DefaultRecordingState -PreviousEndpointId $prev }
    $set = Set-DefaultRecordingDeviceByName -NameNeedle $script:SteamMicCaptureNeedle
    if ($set.Ok) {
        Save-ClientMicSinkPreference -Sink 'steam-mic' -Detail "Set-SteamVacAudioFormat; $($set.Message)"
        Write-Host "[OK] $($set.Message)" -ForegroundColor Green
    } else {
        Write-Host "[WARN] $($set.Message)" -ForegroundColor Yellow
    }
} else {
    Save-ClientMicSinkPreference -Sink 'steam-mic' -Detail 'Set-SteamVacAudioFormat (format only)'
}

exit $(if ($fmt.Ok) { 0 } else { 1 })
