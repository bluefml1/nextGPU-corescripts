#Requires -Version 5.1
[CmdletBinding()]
param(
    [switch]$SetAsDefaultRecording,
    [switch]$ForceReinstall
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ClientMicAudio.ps1')

function Write-Step([string]$m) { Write-Host "[*] $m" -ForegroundColor Cyan }
function Write-Ok([string]$m) { Write-Host "[OK] $m" -ForegroundColor Green }
function Write-Warn([string]$m) { Write-Host "[WARN] $m" -ForegroundColor Yellow }
function Write-Fail([string]$m) { Write-Host "[FAIL] $m" -ForegroundColor Red }

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).
    IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Fail 'Administrator rights required.'
    exit 1
}

Write-Step 'Checking for existing Steam Streaming Microphone devices...'
$before = Find-SteamStreamingMicDevices -AllStates
if ($before.HasCaptureAny -or $before.HasRenderAny) {
    Write-Host "  Capture(any)=$($before.HasCaptureAny) active=$($before.HasCapture); Render(any)=$($before.HasRenderAny) active=$($before.HasRender)" -ForegroundColor DarkGray
    foreach ($d in @($before.CaptureAll)) {
        Write-Host "  Capture [$($d.StateName)] $($d.Name)" -ForegroundColor DarkGray
    }
    foreach ($d in @($before.RenderAll)) {
        Write-Host "  Render  [$($d.StateName)] $($d.Name)" -ForegroundColor DarkGray
    }
}

if ($before.HasCapture -and $before.HasRender -and -not $ForceReinstall) {
    Write-Ok "Already present and ACTIVE. Capture=$($before.Capture.Name -join ', '); Render=$($before.Render.Name -join ', ')"
}
else {
    $pnp = @(Get-SteamMicPnpDevices)
    $pnpMic = @($pnp | Where-Object { $_.InstanceId -like 'ROOT\SteamStreamingMicrophone*' -or $_.FriendlyName -like '*Steam Streaming Microphone*' })
    Write-Host "  PnP Steam audio devices: $($pnp.Count) (mic nodes: $($pnpMic.Count))" -ForegroundColor DarkGray
    foreach ($d in $pnp) {
        Write-Host "  PnP [$($d.Status)] $($d.FriendlyName) :: $($d.InstanceId)" -ForegroundColor DarkGray
    }

    $needForce = $ForceReinstall -or ($pnpMic.Count -gt 0 -and -not $before.HasCapture)
    if ($needForce) {
        Write-Step 'Force reinstall: remove ROOT devices + oem packages, reinstall INF, start Steam + Audiosrv...'
        Write-Host '  (PnP OK without MMDevices Capture means the VAC never bound to the audio endpoint builder)' -ForegroundColor DarkGray
        $rep = Repair-SteamStreamingMicForceReinstall
        foreach ($m in @($rep.Messages)) {
            Write-Host "  $m" -ForegroundColor DarkGray
        }
        if (-not $rep.Ok) {
            Write-Warn 'Force reinstall finished but Capture still not ACTIVE — continuing enable pass.'
        }
    }
    elseif ($pnpMic.Count -eq 0) {
        Write-Step 'Locating Steam audio INFs (Common Files\Steam\drivers + Steam client)...'
        $planned = @(Get-SteamAudioInfPaths)
        if ($planned.Count -gt 0) {
            Write-Host "  Will install: $($planned -join '; ')" -ForegroundColor DarkGray
        }
        else {
            Write-Warn 'No Steam audio INFs discovered yet.'
        }

        Write-Step 'Installing Steam audio drivers (Microphone + Speakers via pnputil)...'
        $inst = Install-SteamAudioDriversInf
        Write-Host "  $($inst.Message)" -ForegroundColor DarkGray
        if ($inst.Infs -and $inst.Infs.Count -gt 0) {
            Write-Host "  INFs: $($inst.Infs -join '; ')" -ForegroundColor DarkGray
        }
        if (-not $inst.Ok -or -not $inst.HasMicInf) {
            Write-Fail $inst.Message
            Write-Warn 'Need SteamStreamingMicrophone.inf under Common Files\Steam\drivers\Windows10\<arch>\ (or Steam client drivers). Speakers INF alone is not enough.'
            Write-SteamMicDiagnostics
            exit 2
        }
    }

    Write-Step 'Starting SteamStreamingMicrophone.sys + Steam client kick + audio stack re-enumerate...'
    $en = Enable-SteamStreamingMicHardware
    foreach ($m in @($en.Messages)) {
        Write-Host "  $m" -ForegroundColor DarkGray
    }
    Start-Sleep -Seconds 8
}

# Second pass if capture still inactive
$check = Find-SteamStreamingMicDevices -AllStates
if (-not $check.HasCapture) {
    Write-Step 'Capture not ACTIVE yet — enable / Steam kick / Audiosrv again...'
    $en2 = Enable-SteamStreamingMicHardware
    foreach ($m in @($en2.Messages)) {
        Write-Host "  $m" -ForegroundColor DarkGray
    }
    Start-Sleep -Seconds 8
    $check = Find-SteamStreamingMicDevices -AllStates
}

# Last resort force reinstall if still missing and we have not already just done one this run via $needForce with success path
if (-not $check.HasCapture) {
    Write-Step 'Still no MM Capture — running force reinstall as last resort...'
    $rep2 = Repair-SteamStreamingMicForceReinstall
    foreach ($m in @($rep2.Messages)) {
        Write-Host "  $m" -ForegroundColor DarkGray
    }
    Start-Sleep -Seconds 5
    $en3 = Enable-SteamStreamingMicHardware
    foreach ($m in @($en3.Messages)) {
        Write-Host "  $m" -ForegroundColor DarkGray
    }
    Start-Sleep -Seconds 8
    $check = Find-SteamStreamingMicDevices -AllStates
}

$after = $check
$rdp = Test-IsRemoteDesktopSession
$steamUsable = $after.HasCapture -or ($after.HasCaptureAny -and $rdp)
if (-not $steamUsable) {
    $ksMm = Test-SteamMicKsWithoutMm
    Write-Fail 'Microphone (Steam Streaming Microphone) WASAPI endpoint not found after driver install/enable.'
    if ($ksMm.Broken) {
        Write-Warn ("KS interfaces present ({0}) but AudioEndpointBuilder created no MMDevices Capture — Steam VAC unusable for WASAPI on this OS build." -f $ksMm.KsCount)
    }
    if ($after.HasCaptureAny) {
        Write-Warn 'Endpoint exists but is not ACTIVE (DISABLED / NOTPRESENT / UNPLUGGED). On RDP this can be a false negative — re-check from console or re-run Test-SteamStreamingMic.ps1.'
    }

    Write-Warn 'Install SteamStreamingMicrophone.inf, reboot if needed, then run Set-SteamVacAudioFormat.ps1.'
    Write-Warn 'Manual Steam attempt: Device Manager → Add legacy hardware → Sound controllers → Valve → Steam Streaming Microphone, then reboot.'
    Write-SteamMicDiagnostics
    exit 3
}

if (-not $after.HasCapture -and $after.HasCaptureAny -and $rdp) {
    Write-Warn 'RDP session: Steam VAC MMDevices present but not ACTIVE here — treating as OK (console/apps can still use VAC).'
}

Save-ClientMicSinkPreference -Sink 'steam-mic' -Detail 'Steam Streaming Microphone MMDevices present'

$capNames = @($after.CaptureAll | ForEach-Object { "$($_.Name) [$($_.StateName)]" }) -join ', '
Write-Ok "Capture: $capNames"
if ($after.HasRender -or $after.HasRenderAny) {
    $renNames = @($after.RenderAll | ForEach-Object { "$($_.Name) [$($_.StateName)]" }) -join ', '
    Write-Ok "Render (injection target): $renNames"
}
else {
    Write-Warn 'Render Speakers (Steam Streaming Microphone) not found yet; enabling once more...'
    $null = Enable-SteamStreamingMicHardware
    Start-Sleep -Seconds 2
    $after = Find-SteamStreamingMicDevices -AllStates
    if ($after.HasRender -or $after.HasRenderAny) {
        Write-Ok "Render (injection target): $((@($after.RenderAll | ForEach-Object { $_.Name })) -join ', ')"
    }
    else {
        Write-Warn 'Render still missing; streamer will retry at session time. Diag:'
        Write-SteamMicDiagnostics
    }
}

Write-Step 'Setting Steam VAC shared format 2ch / 32-bit / 48000 Hz (VAC only, not VB-Cable)...'
$fmt = Set-SteamVacSharedAudioFormat
if ($fmt.Ok) { Write-Ok $fmt.Message } else { Write-Warn $fmt.Message }
foreach ($m in @($fmt.Messages)) { Write-Host "  $m" -ForegroundColor DarkGray }

if ($SetAsDefaultRecording) {
    Write-Step 'Saving previous default recording and setting Steam Streaming Microphone...'
    $prev = Get-CurrentDefaultCaptureEndpointId
    if ($prev) { Save-DefaultRecordingState -PreviousEndpointId $prev }
    $set = Set-DefaultRecordingDeviceByName -NameNeedle $script:SteamMicCaptureNeedle
    if ($set.Ok) { Write-Ok $set.Message } else { Write-Warn $set.Message }
}

Write-Ok 'Steam Streaming Microphone install/verify finished.'
exit 0
