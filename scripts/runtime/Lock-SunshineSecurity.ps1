#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  A9: Unique Sunshine Web UI credentials per host + ACL lock on Sunshine config/install.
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

function New-RandomPassword([int]$Length = 24) {
    $chars = 'abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789!@#$%'
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $bytes = New-Object byte[] $Length
    $rng.GetBytes($bytes)
    -join ($bytes | ForEach-Object { $chars[$_ % $chars.Length] })
}

$roots = @(Get-SunshineRoots)
if ($StatusOnly) {
    if ($roots.Count -eq 0) { Write-Host 'FAIL: Sunshine install not found'; exit 1 }
    foreach ($r in $roots) { Write-Host "OK: $r" }
    $credStore = Join-Path $env:ProgramData 'nextGPU\sunshine-webui.cred'
    if (Test-Path -LiteralPath $credStore) { Write-Host 'OK: unique cred store present' } else { Write-Host 'WARN: no unique cred store yet' }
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

if (-not $AclOnly -and ($RotateCredentials -or -not (Test-Path (Join-Path $env:ProgramData 'nextGPU\sunshine-webui.cred')))) {
    $user = 'ng-' + ([guid]::NewGuid().ToString('N').Substring(0, 8))
    $pass = New-RandomPassword 28
    $exeCandidates = @(
        (Join-Path ${env:ProgramFiles} 'Sunshine\sunshine.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Sunshine\sunshine.exe')
    )
    $exe = $exeCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if ($exe) {
        & $exe --creds $user $pass
        $storeDir = Join-Path $env:ProgramData 'nextGPU'
        New-Item -ItemType Directory -Force -Path $storeDir | Out-Null
        $store = Join-Path $storeDir 'sunshine-webui.cred'
        $plain = "{0}`n{1}" -f $user, $pass
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($plain)
        $prot = [System.Security.Cryptography.ProtectedData]::Protect(
            $bytes, $null, [System.Security.Cryptography.DataProtectionScope]::LocalMachine)
        [System.IO.File]::WriteAllBytes($store, $prot)
        # ACL store: SYSTEM + Admins only
        $acl = Get-Acl -LiteralPath $store
        $acl.SetAccessRuleProtection($true, $false)
        foreach ($sid in @('S-1-5-18', 'S-1-5-32-544')) {
            $id = New-Object System.Security.Principal.SecurityIdentifier($sid)
            $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule(
                $id, 'FullControl', 'None', 'None', 'Allow')))
        }
        Set-Acl -LiteralPath $store -AclObject $acl
        Write-SecLog "Rotated Sunshine Web UI creds user=$user (password in DPAPI store)"
        Write-Host "Sunshine Web UI user: $user"
        Write-Host "Password stored (DPAPI LocalMachine): $store"
    }
    else {
        Write-SecLog 'WARN: sunshine.exe not found; creds not rotated'
    }
}

Write-SecLog 'Lock-SunshineSecurity done'
