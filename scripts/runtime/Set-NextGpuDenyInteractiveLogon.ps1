#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Deny interactive logon for NextGPU-Admin only (Service elevate account).

  Do NOT include NextGPU-Authority / ops RDP accounts — hosts are set up over RDP as Authority.
  secedit replaces the entire SeDenyInteractiveLogonRight list with -Accounts.
#>
param(
    # Exact local user names only (default: elevate account). Never pass NextGPU-Authority.
    [string[]]$Accounts = @('NextGPU-Admin')
)

$allowedDenyInteractive = @('NextGPU-Admin')
$blockedOps = @('NextGPU-Authority', 'Administrator', 'nextGPU', 'nextGPU-steam')
foreach ($a in $Accounts) {
    $name = $a.Trim()
    if ($blockedOps -contains $name -or $name -like '*Authority*') {
        throw "Refusing interactive-deny for ops/renter account '$name'. Allowed: $($allowedDenyInteractive -join ', ')."
    }
    if ($allowedDenyInteractive -notcontains $name) {
        throw "Refusing '$name'. Interactive deny is limited to exact names: $($allowedDenyInteractive -join ', ')."
    }
}
$Accounts = @($Accounts | ForEach-Object { $_.Trim() } | Select-Object -Unique)

$cfg = Join-Path $env:TEMP 'nextgpu-deny-interactive.inf'
$db = Join-Path $env:TEMP 'nextgpu-deny-interactive.sdb'
$names = ($Accounts | Where-Object { Get-LocalUser -Name $_ -ErrorAction SilentlyContinue }) -join ','
if (-not $names) {
    Write-Host 'NextGPU-Admin not found yet; nothing to deny. Create Admin first (Security → Host).'
    exit 0
}

# secedit privilege: SeDenyInteractiveLogonRight
$inf = @"
[Unicode]
Unicode=yes
[Privilege Rights]
SeDenyInteractiveLogonRight = $names
[Version]
signature="`$CHICAGO`$"
Revision=1
"@
Set-Content -LiteralPath $cfg -Value $inf -Encoding Unicode
& secedit /configure /db $db /cfg $cfg /areas USER_RIGHTS | Out-Host
Write-Host "SeDenyInteractiveLogonRight set to: $names"
Write-Host 'NextGPU-Authority and other ops RDP accounts are NOT denied (required for host setup).'
Write-Host 'Note: secedit USER_RIGHTS replaces this right with the list above. Verify in secpol: Deny log on locally / Deny log on through Remote Desktop Services.'
