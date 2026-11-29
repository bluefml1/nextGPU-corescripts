#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Emergency: turn AppLocker Exe/Script collections to NotConfigured and ensure AppIDSvc can be managed.
  Use from WinRE or an elevated session if shell deny locked ops (should not happen after Allow break-glass).
#>
param(
    [switch]$DisableAppIdService
)

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'AppLocker-Common.ps1')
Invoke-NextGpuRequireWindowsPowerShell51 -ScriptPath $PSCommandPath -BoundParameters $PSBoundParameters
Import-NextGpuAppLockerModule

$xml = @'
<AppLockerPolicy Version="1">
  <RuleCollection Type="Exe" EnforcementMode="NotConfigured" />
  <RuleCollection Type="Dll" EnforcementMode="NotConfigured" />
  <RuleCollection Type="Script" EnforcementMode="NotConfigured" />
  <RuleCollection Type="Msi" EnforcementMode="NotConfigured" />
  <RuleCollection Type="Appx" EnforcementMode="NotConfigured" />
</AppLockerPolicy>
'@
$out = Join-Path $env:TEMP 'nextgpu-applocker-clear.xml'
Set-Content -LiteralPath $out -Value $xml -Encoding Unicode
try {
    Set-AppLockerPolicy -XmlPolicy $out -ErrorAction Stop
    Write-Host 'AppLocker collections set to NotConfigured.'
}
catch {
    Write-Warning "Set-AppLockerPolicy failed: $($_.Exception.Message)"
    Write-Host 'If shells are blocked, boot WinRE and delete HKLM\SOFTWARE\Policies\Microsoft\Windows\SrpV2'
}

if ($DisableAppIdService) {
    Set-Service -Name AppIDSvc -StartupType Disabled -ErrorAction SilentlyContinue
    Stop-Service -Name AppIDSvc -Force -ErrorAction SilentlyContinue
    Write-Host 'AppIDSvc disabled.'
}
else {
    Write-Host 'AppIDSvc left as-is. Pass -DisableAppIdService to disable Application Identity.'
}
