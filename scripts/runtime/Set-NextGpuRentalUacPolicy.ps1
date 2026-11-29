#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  A10: Disable UAC elevate path for standard users (ConsentPromptBehaviorUser=0).
#>
param(
    [ValidateSet('Apply', 'Status')]
    [string]$Action = 'Apply'
)

$path = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
$name = 'ConsentPromptBehaviorUser'

if ($Action -eq 'Status') {
    $v = (Get-ItemProperty -LiteralPath $path -Name $name -ErrorAction SilentlyContinue).$name
    Write-Host ("ConsentPromptBehaviorUser={0}" -f $(if ($null -eq $v) { '(missing)' } else { $v }))
    if ($v -eq 0) { Write-Host 'PASS: user UAC elevate disabled' } else { Write-Host 'FAIL: expected 0' }
    exit 0
}

New-Item -Path $path -Force | Out-Null
Set-ItemProperty -LiteralPath $path -Name $name -Value 0 -Type DWord
# PromptBehaviorAdmin: keep prompting admins (5 = prompt on secure desktop) — do not weaken Admin
Write-Host 'Applied ConsentPromptBehaviorUser=0 (standard users cannot elevate via UAC prompt).'
