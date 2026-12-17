#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Write %ProgramData%\nextGPU\repo-root.txt so Sunshine launchGame / hooks find scripts\runtime.

.DESCRIPTION
  Required for Steam-as-nextGPU-steam (Start-NextGpuSteamClient.ps1) and session-appid bind
  when launchGame.ps1 runs as SYSTEM from Task Scheduler.
#>
param(
    [string]$RepoRoot = '',
    [switch]$Status
)

$ErrorActionPreference = 'Stop'
$marker = Join-Path $env:ProgramData 'nextGPU\repo-root.txt'

function Resolve-CandidateRoot {
    param([string]$Override)
    if (-not [string]::IsNullOrWhiteSpace($Override)) {
        return $Override.Trim().TrimEnd('\')
    }
    if (-not [string]::IsNullOrWhiteSpace($env:NEXTGPU_REPO_ROOT)) {
        return $env:NEXTGPU_REPO_ROOT.Trim().TrimEnd('\')
    }
    if (Test-Path -LiteralPath $marker) {
        try {
            $existing = (Get-Content -LiteralPath $marker -Raw -ErrorAction Stop).Trim().TrimEnd('\')
            if ($existing) { return $existing }
        }
        catch { }
    }
    # scripts\runtime\Set-NextGpuRepoRoot.ps1 → repo root
    return (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
}

function Test-ValidRepoRoot {
    param([string]$Root)
    if ([string]::IsNullOrWhiteSpace($Root)) { return $false }
    if ($Root -ieq (Join-Path $env:ProgramData 'nextGPU')) { return $false }
    $runtime = Join-Path $Root 'scripts\runtime'
    $steam = Join-Path $runtime 'Start-NextGpuSteamClient.ps1'
    return (Test-Path -LiteralPath $runtime) -and (Test-Path -LiteralPath $steam)
}

if ($Status) {
    Write-Host "Marker: $marker"
    if (Test-Path -LiteralPath $marker) {
        $v = (Get-Content -LiteralPath $marker -Raw).Trim()
        Write-Host "Value: $v"
        Write-Host ("Valid: {0}" -f (Test-ValidRepoRoot -Root $v))
        Write-Host ("Start-NextGpuSteamClient: {0}" -f (Test-Path -LiteralPath (Join-Path $v 'scripts\runtime\Start-NextGpuSteamClient.ps1')))
    }
    else {
        Write-Host 'Value: (missing)'
    }
    exit 0
}

$root = Resolve-CandidateRoot -Override $RepoRoot
if (-not (Test-ValidRepoRoot -Root $root)) {
    throw "Invalid repo root '$root'. Need scripts\runtime\Start-NextGpuSteamClient.ps1 under the corescripts tree."
}

$dir = Split-Path $marker -Parent
if (-not (Test-Path -LiteralPath $dir)) {
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
}

Set-Content -LiteralPath $marker -Value $root -Encoding ascii -Force
try {
    $acl = Get-Acl -LiteralPath $marker
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($a in @($acl.Access)) { $null = $acl.RemoveAccessRule($a) }
    foreach ($sidValue in @('S-1-5-18', 'S-1-5-32-544')) {
        $sid = New-Object System.Security.Principal.SecurityIdentifier($sidValue)
        $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule(
            $sid, 'FullControl', 'Allow')))
    }
    $users = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-32-545')
    $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule(
        $users, 'ReadAndExecute', 'Allow')))
    Set-Acl -LiteralPath $marker -AclObject $acl
}
catch {
    Write-Warning "ACL on repo-root.txt: $($_.Exception.Message)"
}

Write-Host "[OK] repo-root.txt -> $root"
Write-Host "     Steam launch / session-appid can resolve scripts\runtime."
exit 0
