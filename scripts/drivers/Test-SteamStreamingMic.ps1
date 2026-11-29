#Requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'
. (Join-Path $PSScriptRoot 'ClientMicAudio.ps1')

$checks = New-Object System.Collections.Generic.List[object]

function Add-Check([string]$Id, [string]$Name, [bool]$Ok, [string]$Detail, [string]$FixAction = '') {
    $checks.Add([pscustomobject]@{
        id        = $Id
        name      = $Name
        ok        = $Ok
        detail    = $Detail
        fixAction = $FixAction
    }) | Out-Null
}

$rdp = Test-IsRemoteDesktopSession
Add-Check 'session' 'Session context' $true $(if ($rdp) { 'RDP/remote — ACTIVE bit may be missing; DeviceDesc match + non-DISABLED counts as ready' } else { 'Local/console' }) ''

$infs = @(Get-SteamAudioInfPaths)
$hasMicInf = [bool]($infs | Where-Object { $_ -match 'SteamStreamingMicrophone\.inf$' })
$infDetail = if ($infs.Count -gt 0) { $infs -join '; ' } else { 'No Steam audio INF under Steam install / CommonProgramFiles (any drive)' }
Add-Check 'inf' 'Steam audio INF present' ($infs.Count -gt 0) $infDetail 'Install-SteamStreamingMic'
Add-Check 'micInf' 'SteamStreamingMicrophone.inf present' $hasMicInf $(if ($hasMicInf) { 'OK' } else { 'Missing mic INF (Speakers-only install cannot create capture)' }) 'Install-SteamStreamingMic'

$devs = Find-SteamStreamingMicDevices -AllStates
$pnp = @(Get-SteamMicPnpDevices)
$pnpMic = @($pnp | Where-Object { $_.InstanceId -like 'ROOT\SteamStreamingMicrophone*' })
$pnpDetail = if ($pnp.Count -gt 0) {
    ($pnp | ForEach-Object { "$($_.Status):$($_.InstanceId)" }) -join '; '
} else { 'No ROOT\SteamStreaming* PnP devices' }
Add-Check 'pnpMic' 'PnP ROOT\SteamStreamingMicrophone' ($pnpMic.Count -gt 0) $pnpDetail 'Install-SteamStreamingMic'

$ksMm = Test-SteamMicKsWithoutMm
Add-Check 'ksInterfaces' 'KS DeviceClasses for STEAMSTREAMING' $ksMm.HasKs $(if ($ksMm.HasKs) { "count=$($ksMm.KsCount)" } else { 'No KS interfaces' }) 'Install-SteamStreamingMic'

$capDetail = if ($devs.HasCapture) {
    ($devs.CaptureAll | ForEach-Object { "$($_.StateName):$($_.Name)/desc=$($_.DeviceDesc)" }) -join '; '
} elseif ($devs.HasCaptureAny) {
    'Present (usable under RDP rules): ' + (($devs.CaptureAll | ForEach-Object { "$($_.StateName):$($_.Name)/desc=$($_.DeviceDesc)" }) -join '; ')
} elseif ($ksMm.Broken) {
    'KS registered but AudioEndpointBuilder created no WASAPI/MMDevices Capture (Win11 Steam VAC limitation)'
} else {
    'Missing capture endpoint (no MMDevices match on FriendlyName or DeviceDesc)'
}
# Pass when ACTIVE *or* endpoint exists and is usable (RDP UNPLUGGED).
$capOk = [bool]($devs.HasCapture -or ($devs.HasCaptureAny -and $rdp))
Add-Check 'capture' 'Microphone (Steam Streaming Microphone) WASAPI' $capOk $capDetail 'Install-SteamStreamingMic'

$renDetail = if ($devs.HasRender) {
    ($devs.RenderAll | ForEach-Object { "$($_.StateName):$($_.Name)/desc=$($_.DeviceDesc)" }) -join '; '
} elseif ($devs.HasRenderAny) {
    'Present (usable under RDP rules): ' + (($devs.RenderAll | ForEach-Object { "$($_.StateName):$($_.Name)/desc=$($_.DeviceDesc)" }) -join '; ')
} elseif ($ksMm.Broken) {
    'KS registered but no WASAPI Render for Steam Streaming Microphone'
} else {
    'Missing render endpoint (injection target)'
}
$renOk = [bool]($devs.HasRender -or ($devs.HasRenderAny -and $rdp))
Add-Check 'render' 'Speakers (Steam Streaming Microphone) WASAPI' $renOk $renDetail 'Install-SteamStreamingMic'

# VB-Cable is optional fallback only — do not fail verify when VAC works.
$vb = Find-VbCableDevices
Add-Check 'vbCable' 'VB-Cable optional fallback' ($true) $(
    if ($vb.Ready) {
        "Ready (optional): Render=$($vb.Render.Name -join ', '); Capture=$($vb.Capture.Name -join ', ')"
    } else {
        'Not installed (OK when Steam VAC is present)'
    }
) ''

$defaultId = Get-CurrentDefaultCaptureEndpointId
$defaultOk = $false
$defaultDetail = "default=$defaultId"
if ($defaultId) {
    $allCap = Get-AudioDeviceList -Flow Capture -AllStates
    $def = $allCap | Where-Object { $_.Id -eq $defaultId -or $defaultId -like "*$($_.Id)*" } | Select-Object -First 1
    if ($def -and $def.IsSteamVac) {
        $defaultOk = $true
        $defaultDetail = "Steam VAC: $($def.Name) desc=$($def.DeviceDesc)"
    } elseif ($def) {
        $defaultDetail = "default=$defaultId name=$($def.Name) (not Steam VAC)"
    }
}
# Under RDP, if Steam endpoints exist, treat default as OK once we prefer Steam (COM often lies).
if (-not $defaultOk -and $rdp -and ($devs.HasCapture -or $devs.HasCaptureAny)) {
    $defaultOk = $true
    $defaultDetail = "RDP: Steam VAC present; COM default may be session redirect ($defaultDetail)"
}
Add-Check 'defaultCapture' 'Default recording usable for client mic' $defaultOk $defaultDetail 'SetDefaultRecording'

$steamReady = ($devs.HasCapture -or ($devs.HasCaptureAny -and $rdp)) -and ($devs.HasRender -or ($devs.HasRenderAny -and $rdp))
$fallbackReady = $vb.Ready

if ($steamReady) {
    Save-ClientMicSinkPreference -Sink 'steam-mic' -Detail 'verify: steam VAC present' | Out-Null
} elseif ($fallbackReady) {
    Save-ClientMicSinkPreference -Sink 'vb-cable' -Detail 'verify: steam VAC missing; VB-Cable ready' | Out-Null
}

$fail = @($checks | Where-Object { -not $_.ok -and $_.id -ne 'vbCable' }).Count
$overall = if ($steamReady -and $defaultOk) {
    'pass'
} elseif ($steamReady) {
    'warn'
} elseif ($fallbackReady) {
    'warn'
} else {
    'fail'
}

$pref = Get-ClientMicSinkPreference
$result = [pscustomobject]@{
    overall = $overall
    sink    = $pref.Sink
    remoteSession = $rdp
    ksWithoutMm = [bool]$ksMm.Broken
    checks  = $checks
    summary = "Client mic verify: $overall sink=$($pref.Sink) (failCount=$fail steamReady=$steamReady rdp=$rdp vbCable=$fallbackReady)"
}

$result | ConvertTo-Json -Depth 6
exit $(if ($overall -eq 'fail') { 1 } else { 0 })
