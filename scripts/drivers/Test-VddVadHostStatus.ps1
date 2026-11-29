#Requires -Version 5.1
[CmdletBinding()]
param(
    [ValidateSet('All', 'Vdd', 'Vad')]
    [string]$Scope = 'All'
)

$ErrorActionPreference = 'Continue'
. (Join-Path $PSScriptRoot 'VddVadCommon.ps1')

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

$vdd = Get-VddHealth
$vad = Get-VadHealth

if ($Scope -in @('All', 'Vdd')) {
    Add-Check 'vddPresent' 'VDD present' $vdd.Present $(if ($vdd.Detail) { $vdd.Detail } else { $vdd.Summary }) 'InstallVddVad'
    Add-Check 'vddReady' 'VDD ready' $vdd.Ready $vdd.Summary 'InstallVddVad'
}

if ($Scope -in @('All', 'Vad')) {
    $primaryOk = ($vad.PrimaryReady.Count -gt 0)
    Add-Check 'vadPrimary' 'VAD primary ready' $primaryOk $(if ($primaryOk) { $vad.PrimaryReady[0].FriendlyName } else { $vad.Summary }) 'InstallVddVad'
    $fallbackOk = ($vad.Fallback.Count -gt 0 -and ($vad.Fallback | Where-Object { $_.Status -eq 'OK' }).Count -gt 0)
    if (-not $fallbackOk) {
        $fallbackOk = @($vad.Fallback | Where-Object { Test-PnpRowReady $_ }).Count -gt 0
    }
    Add-Check 'vadFallback' 'VB-CABLE fallback present' $fallbackOk $(if ($vad.Fallback.Count -gt 0) { ($vad.Fallback | ForEach-Object FriendlyName) -join '; ' } else { 'No VB-CABLE' }) 'InstallVadFallback'
    Add-Check 'vadReady' 'Any usable virtual audio (primary or fallback)' $vad.Ready $vad.Summary $(if ($vad.NeedsFallback) { 'InstallVadFallback' } else { 'InstallVddVad' })
    Add-Check 'vadNeedsFallback' 'VAD does not need fallback' (-not $vad.NeedsFallback) $(if ($vad.NeedsFallback) { 'Primary VAD unusable (e.g. Code 52); run VAD Fallback' } else { 'OK' }) 'InstallVadFallback'
}

$fail = @($checks | Where-Object { -not $_.ok -and $_.id -ne 'vadFallback' -and $_.id -ne 'vadNeedsFallback' }).Count
$needsFb = $vad.NeedsFallback
$overall = if ($Scope -eq 'Vdd') {
    if ($vdd.Ready) { 'pass' } elseif ($vdd.Present) { 'warn' } else { 'fail' }
}
elseif ($Scope -eq 'Vad') {
    if ($vad.Ready -and -not $needsFb) { 'pass' } elseif ($vad.Ready -or $needsFb) { 'warn' } else { 'fail' }
}
else {
    if ($vdd.Ready -and $vad.Ready -and -not $needsFb) { 'pass' }
    elseif ($vdd.Ready -or $vad.Ready) { 'warn' }
    else { 'fail' }
}

[pscustomobject]@{
    overall       = $overall
    needsFallback = [bool]$needsFb
    checks        = $checks
    summary       = "VDD/VAD verify ($Scope): $overall"
} | ConvertTo-Json -Depth 6

exit $(if ($overall -eq 'fail') { 1 } else { 0 })
