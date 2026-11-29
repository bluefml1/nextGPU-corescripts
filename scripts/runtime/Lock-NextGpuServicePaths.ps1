#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  A12: Harden NextGPU / Sunshine / ProgramData\nextGPU so Users/nextGPU cannot Modify binaries or config trees.
#>
param(
    [switch]$StatusOnly
)

$ErrorActionPreference = 'Stop'
$logDir = Join-Path $env:ProgramData 'nextGPU\logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$log = Join-Path $logDir 'security-service-paths.log'

function Write-SecLog([string]$m) {
    $line = "[{0}] {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m
    Add-Content -LiteralPath $log -Value $line -Encoding UTF8
    Write-Host $line
}

function Set-AdminSystemOnlyAcl {
    param([Parameter(Mandatory)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return $false }
    $acl = Get-Acl -LiteralPath $Path
    $acl.SetAccessRuleProtection($true, $false)
    $inherit = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
    $prop = [System.Security.AccessControl.PropagationFlags]::None
    $full = [System.Security.AccessControl.FileSystemRights]::FullControl
    $readExec = [System.Security.AccessControl.FileSystemRights]::ReadAndExecute
    foreach ($sid in @('S-1-5-18', 'S-1-5-32-544')) {
        $id = New-Object System.Security.Principal.SecurityIdentifier($sid)
        $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule(
            $id, $full, $inherit, $prop, 'Allow')))
    }
    # Authenticated Users RX so services can still load where needed; no Modify/Write/Delete
    $auth = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-11')
    $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule(
        $auth, $readExec, $inherit, $prop, 'Allow')))
    Set-Acl -LiteralPath $Path -AclObject $acl
    return $true
}

$targets = @(
    (Join-Path $env:ProgramData 'nextGPU'),
    (Join-Path ${env:ProgramFiles} 'NextGPU'),
    (Join-Path ${env:ProgramFiles} 'Sunshine'),
    (Join-Path ${env:ProgramFiles(x86)} 'Sunshine')
) | Where-Object { $_ -and (Test-Path -LiteralPath $_) }

if ($StatusOnly) {
    foreach ($t in $targets) {
        Write-Host "OK path exists: $t"
    }
    if ($targets.Count -eq 0) { Write-Host 'WARN: no NextGPU/Sunshine/ProgramData\nextGPU paths found' }
    exit 0
}

Write-SecLog 'Lock-NextGpuServicePaths start'
foreach ($t in $targets) {
    if (Set-AdminSystemOnlyAcl -Path $t) {
        Write-SecLog "Locked ACL: $t"
    }
}
Write-SecLog 'Lock-NextGpuServicePaths done'
Write-Host 'Done. See' $log
