#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  A9: Lock Sunshine config/install ACLs and ensure shared Web UI credentials (bluefml1 / letmeinpls).

.DESCRIPTION
  Rental ops accept a shared Sunshine Web UI password. -RotateCredentials sets the fleet
  username/password (not a unique per-host secret) and stores a copy under ProgramData for
  helpers / Security chip. Use -AclOnly to harden folders without changing the password.
#>
param(
    [switch]$RotateCredentials,
    [switch]$AclOnly,
    [switch]$StatusOnly
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security
$logDir = Join-Path $env:ProgramData 'nextGPU\logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$log = Join-Path $logDir 'security-sunshine.log'

$FleetUser = 'bluefml1'
$FleetPassword = 'letmeinpls'

function Write-SecLog([string]$m) {
    $line = "[{0}] {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m
    Add-Content -LiteralPath $log -Value $line -Encoding UTF8
    Write-Host $line
}

function Get-SunshineRoots {
    @(
        (Join-Path ${env:ProgramFiles} 'Sunshine'),
        (Join-Path ${env:ProgramFiles(x86)} 'Sunshine'),
        (Join-Path $env:ProgramData 'Sunshine')
    ) | Where-Object { $_ -and (Test-Path -LiteralPath $_) }
}

function Set-AdminSystemAcl([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $acl = Get-Acl -LiteralPath $Path
    $acl.SetAccessRuleProtection($true, $false)
    $inherit = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
    $prop = [System.Security.AccessControl.PropagationFlags]::None
    $full = [System.Security.AccessControl.FileSystemRights]::FullControl
    foreach ($sid in @('S-1-5-18', 'S-1-5-32-544')) {
        $id = New-Object System.Security.Principal.SecurityIdentifier($sid)
        $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule(
            $id, $full, $inherit, $prop, 'Allow')))
    }
    Set-Acl -LiteralPath $Path -AclObject $acl
}

function Save-FleetCredStore {
    param(
        [Parameter(Mandatory)][string]$User,
        [Parameter(Mandatory)][string]$Password
    )

    $storeDir = Join-Path $env:ProgramData 'nextGPU'
    New-Item -ItemType Directory -Force -Path $storeDir | Out-Null
    $store = Join-Path $storeDir 'sunshine-webui.cred'
    $plain = "{0}`n{1}" -f $User, $Password
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($plain)
    $prot = [System.Security.Cryptography.ProtectedData]::Protect(
        $bytes, $null, [System.Security.Cryptography.DataProtectionScope]::LocalMachine)
    [System.IO.File]::WriteAllBytes($store, $prot)
    $acl = Get-Acl -LiteralPath $store
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($sid in @('S-1-5-18', 'S-1-5-32-544')) {
        $id = New-Object System.Security.Principal.SecurityIdentifier($sid)
        $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule(
            $id, 'FullControl', 'None', 'None', 'Allow')))
    }
    Set-Acl -LiteralPath $store -AclObject $acl
    return $store
}

$roots = @(Get-SunshineRoots)
$credStore = Join-Path $env:ProgramData 'nextGPU\sunshine-webui.cred'
if ($StatusOnly) {
    if ($roots.Count -eq 0) { Write-Host 'FAIL: Sunshine install not found'; exit 1 }
    foreach ($r in $roots) { Write-Host "OK: $r" }
    if (Test-Path -LiteralPath $credStore) { Write-Host "OK: cred store present ($FleetUser fleet password)" }
    else { Write-Host 'WARN: no cred store yet' }
    exit 0
}

if ($roots.Count -eq 0) {
    Write-SecLog 'Sunshine not installed — ACL skipped'
    exit 0
}

Write-SecLog 'Lock-SunshineSecurity start'
foreach ($r in $roots) {
    Set-AdminSystemAcl -Path $r
    Write-SecLog "ACL locked: $r"
}

if (-not $AclOnly -and ($RotateCredentials -or -not (Test-Path -LiteralPath $credStore))) {
    $exeCandidates = @(
        (Join-Path ${env:ProgramFiles} 'Sunshine\sunshine.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Sunshine\sunshine.exe')
    )
    $exe = $exeCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if ($exe) {
        & $exe --creds $FleetUser $FleetPassword
        $store = Save-FleetCredStore -User $FleetUser -Password $FleetPassword
        Write-SecLog "Sunshine Web UI creds set user=$FleetUser (fleet password; store=$store)"
        Write-Host "Sunshine Web UI user: $FleetUser"
        Write-Host "Password: $FleetPassword"
        Write-Host "Credential store (DPAPI LocalMachine): $store"
    }
    else {
        Write-SecLog 'WARN: sunshine.exe not found; creds not set'
    }
}

Write-SecLog 'Lock-SunshineSecurity done'
