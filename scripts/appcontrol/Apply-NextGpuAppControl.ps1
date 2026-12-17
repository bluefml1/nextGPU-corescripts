#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  AppLocker: Deny for exact rental user nextGPU; Allow=* for BUILTIN\Administrators;
  NextGPU-Admin is excluded from ops shells (Deny shell tools — interactive already denied).

.DESCRIPTION
  NextGPU-Authority is typically the renamed built-in admin (in Administrators) — covered by
  the Administrators Allow, not a special single-name allow.
  NextGPU-Admin stays in Administrators for Service elevate, but shell tools are Denied for that
  exact user so ops break-glass is "all admins except NextGPU-Admin".
#>
param(
    [ValidateSet('UserPaths', 'LolBin', 'Shell', 'All')]
    [string]$Profile = 'All',
    [ValidateSet('Audit', 'Enforce', 'NotConfigured')]
    [string]$Enforcement = 'Audit',
    [string]$RenterUser = 'nextGPU',
    [string]$ElevateUser = 'NextGPU-Admin'
)

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'AppLocker-Common.ps1')
Invoke-NextGpuRequireWindowsPowerShell51 -ScriptPath $PSCommandPath -BoundParameters $PSBoundParameters
Import-NextGpuAppLockerModule

if ($RenterUser -ne 'nextGPU') {
    throw "RenterUser must be exact name 'nextGPU' (got '$RenterUser')."
}
if ($ElevateUser -ne 'NextGPU-Admin') {
    throw "ElevateUser must be exact name 'NextGPU-Admin' (got '$ElevateUser')."
}

$renter = Get-LocalUser -Name $RenterUser -ErrorAction Stop
$renterSid = $renter.SID.Value
$elevate = Get-LocalUser -Name $ElevateUser -ErrorAction SilentlyContinue
$elevateSid = if ($elevate) { $elevate.SID.Value } else { $null }

$administratorsSid = 'S-1-5-32-544' # BUILTIN\Administrators — all admin accounts (incl. renamed Authority)

function New-Rule([string]$Name, [string]$Path, [string]$Action, [string]$UserSid, [string]$Description) {
    $id = [guid]::NewGuid().ToString()
@"
      <FilePathRule Id="$id" Name="$Name" Description="$Description" UserOrGroupSid="$UserSid" Action="$Action">
        <Conditions>
          <FilePathCondition Path="$Path" />
        </Conditions>
      </FilePathRule>
"@
}

$rules = [System.Collections.Generic.List[string]]::new()

# All Administrators (NextGPU-Authority renamed admin, other ops admins, …)
$rules.Add((New-Rule 'Allow Administrators all' '*' 'Allow' $administratorsSid `
        'All local Administrators members — ops RDP/setup (Authority is typically renamed Administrator)'))

function Add-RenterDeny([string]$Name, [string]$Path) {
    $rules.Add((New-Rule $Name $Path 'Deny' $renterSid "Deny for exact user $RenterUser only"))
}

function Add-ElevateShellDeny([string]$Name, [string]$Path) {
    if (-not $elevateSid) { return }
    # Deny wins over Administrators Allow for this exact user on shell tools only.
    $rules.Add((New-Rule $Name $Path 'Deny' $elevateSid "Exclude $ElevateUser from ops shells (elevate account only)"))
}

if ($Profile -in 'UserPaths', 'All') {
    Add-RenterDeny 'Deny Downloads exe' "%OSDRIVE%\Users\$RenterUser\Downloads\*"
    Add-RenterDeny 'Deny Desktop exe' "%OSDRIVE%\Users\$RenterUser\Desktop\*"
    Add-RenterDeny 'Deny Temp exe' "%OSDRIVE%\Users\$RenterUser\AppData\Local\Temp\*"
}
if ($Profile -in 'LolBin', 'All') {
    foreach ($p in @(
            '%SYSTEM32%\mshta.exe', '%SYSTEM32%\rundll32.exe', '%SYSTEM32%\regsvr32.exe',
            '%SYSTEM32%\certutil.exe', '%SYSTEM32%\bitsadmin.exe',
            '%SYSTEM32%\wscript.exe', '%SYSTEM32%\cscript.exe', '%SYSTEM32%\msbuild.exe',
            '%WINDIR%\SysWOW64\mshta.exe', '%WINDIR%\SysWOW64\rundll32.exe', '%WINDIR%\SysWOW64\regsvr32.exe'
        )) {
        Add-RenterDeny "Deny $p" $p
    }
}
if ($Profile -in 'Shell', 'All') {
    $shells = @(
        '%SYSTEM32%\cmd.exe', '%WINDIR%\SysWOW64\cmd.exe',
        '%SYSTEM32%\WindowsPowerShell\v1.0\powershell.exe',
        '%WINDIR%\SysWOW64\WindowsPowerShell\v1.0\powershell.exe',
        '%PROGRAMFILES%\PowerShell\7\pwsh.exe',
        '%SYSTEM32%\regedit.exe', '%WINDIR%\regedit.exe',
        '%SYSTEM32%\Taskmgr.exe'
    )
    foreach ($p in $shells) {
        Add-RenterDeny "Deny shell $p" $p
        Add-ElevateShellDeny "Deny elevate-shell $p" $p
    }
}

$mode = switch ($Enforcement) {
    'Enforce' { 'Enabled' }
    'NotConfigured' { 'NotConfigured' }
    default { 'AuditOnly' }
}

$xml = @"
<AppLockerPolicy Version="1">
  <RuleCollection Type="Exe" EnforcementMode="$mode">
$($rules -join "`n")
  </RuleCollection>
  <RuleCollection Type="Dll" EnforcementMode="NotConfigured" />
  <RuleCollection Type="Script" EnforcementMode="NotConfigured" />
  <RuleCollection Type="Msi" EnforcementMode="NotConfigured" />
  <RuleCollection Type="Appx" EnforcementMode="NotConfigured" />
</AppLockerPolicy>
"@

$out = Join-Path $PSScriptRoot 'generated-applocker.xml'
Set-Content -LiteralPath $out -Value $xml -Encoding Unicode
Set-Service -Name AppIDSvc -StartupType Automatic -ErrorAction SilentlyContinue
Start-Service -Name AppIDSvc -ErrorAction SilentlyContinue
Set-AppLockerPolicy -XmlPolicy $out -ErrorAction Stop

Write-Host "Allow=* : BUILTIN\Administrators ($administratorsSid) — all admin accounts (e.g. renamed Authority)"
Write-Host "Deny    : exact user $RenterUser ($renterSid) for profile=$Profile"
if ($elevateSid) {
    Write-Host "Exclude : exact user $ElevateUser ($elevateSid) — shell tools Denied (Deny beats Administrators Allow); games still Allow via Administrators"
}
else {
    Write-Warning "$ElevateUser not found — shell exclude for elevate account skipped"
}
Write-Host "Enforcement=$mode (Script NotConfigured; local policy replaced)"
Write-Host "Policy file: $out"
if ($Enforcement -eq 'Enforce') {
    Write-Host 'WARN: Confirm an Administrators member other than NextGPU-Admin can open powershell.exe before leaving the host.'
}
