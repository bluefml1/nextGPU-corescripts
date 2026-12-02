#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Clear interactive / RDP deny rights previously applied for NextGPU-Admin (recovery).

.DESCRIPTION
  Deny interactive / deny RDP for NextGPU-Admin is RETIRED — do not re-apply.
  This script only clears SeDenyInteractiveLogonRight and SeDenyRemoteInteractiveLogonRight
  (empties those lists) and ensures SeRemoteInteractiveLogonRight includes Administrators
  + Remote Desktop Users so ops RDP works again after an older wipe.
#>
param(
    [switch]$StatusOnly
)

$ErrorActionPreference = 'Stop'

function Export-UserRightsInf {
    param([string]$CfgPath)
    if (Test-Path -LiteralPath $CfgPath) { Remove-Item -LiteralPath $CfgPath -Force -ErrorAction SilentlyContinue }
    $export = Start-Process -FilePath 'secedit.exe' -ArgumentList @('/export', '/cfg', $CfgPath, '/areas', 'USER_RIGHTS', '/quiet') `
        -Wait -PassThru -WindowStyle Hidden
    if ($export.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $CfgPath)) {
        throw "secedit /export failed (exit $($export.ExitCode)). Run elevated."
    }
}

function Show-InteractiveLogonStatus {
    $cfg = Join-Path $env:TEMP ("nextgpu-deny-status-{0}.inf" -f [guid]::NewGuid().ToString('n'))
    try {
        Export-UserRightsInf -CfgPath $cfg
        Write-Host '=== USER_RIGHTS (interactive / RDP) ==='
        Select-String -Path $cfg -Pattern 'SeDenyInteractiveLogonRight|SeDenyRemoteInteractiveLogonRight|SeRemoteInteractiveLogonRight|SeInteractiveLogonRight' |
            ForEach-Object { Write-Host $_.Line }
    }
    finally {
        Remove-Item -LiteralPath $cfg -Force -ErrorAction SilentlyContinue
    }
}

if ($StatusOnly) {
    Show-InteractiveLogonStatus
    exit 0
}

$cfgPath = Join-Path $env:TEMP ("nextgpu_clear_deny_interactive_{0}.inf" -f [guid]::NewGuid().ToString('n'))
$dbPath = Join-Path $env:TEMP ("nextgpu_clear_deny_interactive_{0}.sdb" -f [guid]::NewGuid().ToString('n'))

Write-Host '[*] Clearing interactive/RDP deny lists (deny for NextGPU-Admin is retired)...'
Export-UserRightsInf -CfgPath $cfgPath

$lines = Get-Content -LiteralPath $cfgPath -Encoding Unicode
$output = New-Object System.Collections.Generic.List[string]
$inPrivilege = $false
$denyLocalSet = $false
$denyRemoteSet = $false
$sawRemoteAllow = $false
$rdpAllow = '*S-1-5-32-544,*S-1-5-32-555' # Administrators + Remote Desktop Users

foreach ($line in $lines) {
    if ($line -match '^\s*\[Privilege Rights\]') {
        $inPrivilege = $true
        [void]$output.Add($line)
        continue
    }
    if ($inPrivilege -and $line -match '^\s*\[') {
        if (-not $denyLocalSet) { [void]$output.Add('SeDenyInteractiveLogonRight =') }
        if (-not $denyRemoteSet) { [void]$output.Add('SeDenyRemoteInteractiveLogonRight =') }
        if (-not $sawRemoteAllow) { [void]$output.Add("SeRemoteInteractiveLogonRight = $rdpAllow") }
        $inPrivilege = $false
    }

    if ($inPrivilege -and $line -match '^\s*SeDenyInteractiveLogonRight\s*=') {
        [void]$output.Add('SeDenyInteractiveLogonRight =')
        $denyLocalSet = $true
        continue
    }
    if ($inPrivilege -and $line -match '^\s*SeDenyRemoteInteractiveLogonRight\s*=') {
        [void]$output.Add('SeDenyRemoteInteractiveLogonRight =')
        $denyRemoteSet = $true
        continue
    }
    if ($inPrivilege -and $line -match '^\s*SeRemoteInteractiveLogonRight\s*=') {
        $sawRemoteAllow = $true
        # Keep existing allow list if non-empty; otherwise restore defaults.
        if ($line -match '=\s*$') {
            [void]$output.Add("SeRemoteInteractiveLogonRight = $rdpAllow")
        }
        else {
            [void]$output.Add($line)
        }
        continue
    }

    [void]$output.Add($line)
}

if ($inPrivilege) {
    if (-not $denyLocalSet) { [void]$output.Add('SeDenyInteractiveLogonRight =') }
    if (-not $denyRemoteSet) { [void]$output.Add('SeDenyRemoteInteractiveLogonRight =') }
    if (-not $sawRemoteAllow) { [void]$output.Add("SeRemoteInteractiveLogonRight = $rdpAllow") }
}

Set-Content -LiteralPath $cfgPath -Value $output -Encoding Unicode

if (Test-Path -LiteralPath $dbPath) { Remove-Item -LiteralPath $dbPath -Force -ErrorAction SilentlyContinue }
$configure = Start-Process -FilePath 'secedit.exe' -ArgumentList @(
    '/configure', '/db', $dbPath, '/cfg', $cfgPath, '/areas', 'USER_RIGHTS'
) -Wait -PassThru -WindowStyle Hidden
if ($configure.ExitCode -ne 0) {
    throw "secedit /configure failed (exit $($configure.ExitCode))"
}

Write-Host 'Cleared SeDenyInteractiveLogonRight and SeDenyRemoteInteractiveLogonRight.'
Write-Host 'Ensured SeRemoteInteractiveLogonRight allows Administrators + Remote Desktop Users.'
Write-Host 'Deny interactive/RDP for NextGPU-Admin is no longer part of Security setup.'

try { Remove-Item -LiteralPath $cfgPath -Force -ErrorAction SilentlyContinue } catch { }
try { Remove-Item -LiteralPath $dbPath -Force -ErrorAction SilentlyContinue } catch { }

Show-InteractiveLogonStatus
