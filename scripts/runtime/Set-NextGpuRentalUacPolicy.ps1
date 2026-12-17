#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  A10: Apply the working-host rental UAC values.

.DESCRIPTION
  Apply writes the same four values measured on the working host:
    EnableLUA=0
    ConsentPromptBehaviorAdmin=0
    ConsentPromptBehaviorUser=0
    PromptOnSecureDesktop=0
  EnableLUA changes take effect after reboot.
#>
param(
    [ValidateSet('Apply', 'Status')]
    [string]$Action = 'Apply'
)

$path = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
$expected = [ordered]@{
    EnableLUA                   = 0
    ConsentPromptBehaviorAdmin  = 0
    ConsentPromptBehaviorUser   = 0
    PromptOnSecureDesktop       = 0
}

function Get-NextGpuUacValue {
    param([string]$Name)
    $item = Get-ItemProperty -LiteralPath $path -Name $Name -ErrorAction SilentlyContinue
    if ($null -eq $item) { return $null }
    return $item.$Name
}

function Write-NextGpuUacStatus {
    $failed = $false
    foreach ($name in $expected.Keys) {
        $value = Get-NextGpuUacValue -Name $name
        $shown = if ($null -eq $value) { '(missing)' } else { "$value" }
        $ok = ($null -ne $value) -and ([int]$value -eq [int]$expected[$name])
        if (-not $ok) { $failed = $true }
        $mark = if ($ok) { 'PASS' } else { 'FAIL' }
        Write-Host ("{0}: {1}={2} (expected {3})" -f $mark, $name, $shown, $expected[$name])
    }
    if ($failed) {
        Write-Host 'FAIL: rental UAC policy is not the working-host policy.'
    }
    else {
        Write-Host 'PASS: rental UAC policy matches the working host. UAC is off.'
    }
    return -not $failed
}

if ($Action -eq 'Status') {
    [void](Write-NextGpuUacStatus)
    exit 0
}

# The Policies\System key already exists. New-Item -Force tries to replace it and Windows denies that.
if (-not (Test-Path -LiteralPath $path)) {
    New-Item -Path $path | Out-Null
}

$luaBefore = Get-NextGpuUacValue -Name 'EnableLUA'
foreach ($name in $expected.Keys) {
    Set-ItemProperty -LiteralPath $path -Name $name -Value ([int]$expected[$name]) -Type DWord -ErrorAction Stop
}

$ok = Write-NextGpuUacStatus
if (-not $ok) {
    Write-Error 'Rental UAC policy did not stick after apply.'
    exit 1
}

Write-Host 'Applied rental UAC policy: EnableLUA=0, ConsentPromptBehaviorAdmin=0, ConsentPromptBehaviorUser=0, PromptOnSecureDesktop=0.'
if ($null -eq $luaBefore -or [int]$luaBefore -ne 0) {
    Write-Host 'Reboot required: EnableLUA was on. UAC stays on until this machine restarts.'
}
