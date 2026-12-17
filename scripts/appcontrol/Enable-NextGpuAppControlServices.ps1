#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Enable Application Identity and AppLocker filter driver (MI / AppLocker prerequisite).
#>
foreach ($name in @('AppIDSvc', 'AppID')) {
    $svc = Get-Service -Name $name -ErrorAction SilentlyContinue
    if (-not $svc) { continue }
    Set-Service -Name $name -StartupType Automatic -ErrorAction SilentlyContinue
    if ($svc.Status -ne 'Running') { Start-Service -Name $name -ErrorAction SilentlyContinue }
    Write-Host "$name : $((Get-Service $name).Status)"
}
$fltr = Get-Service -Name 'AppLockerFltr' -ErrorAction SilentlyContinue
if ($fltr) {
    Write-Host "AppLockerFltr: $($fltr.Status) start=$($fltr.StartType)"
}
else {
    Write-Host 'AppLockerFltr service name not present on this SKU (filter may load with AppID).'
}
Write-Host 'WDAC Option 13 / publisher policy: deploy a signed WDAC policy on the gold image (one reboot). See docs/PRIV-ESC-CHECKLIST.md.'
