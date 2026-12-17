#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  List or clear path-filtered IFEO Debuggers for Steam-library Admin helpers.

.DESCRIPTION
  NextGPUService registers FilterFullPath IFEO for requireAdministrator helpers
  under a Steam install dir at Play time. Debugger is
  NextGPU.Launcher --ensure-admin-helper. This script does not register game EXEs.
#>
[CmdletBinding()]
param(
    [switch]$Clear,
    [switch]$Status
)

$ErrorActionPreference = 'Stop'
if (-not $Clear -and -not $Status) { $Status = $true }

$ifeoRoot = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options'
$flag = '--ensure-admin-helper'

function Get-AdminHelperIfeoEntries {
    $list = New-Object System.Collections.ArrayList
    if (-not (Test-Path -LiteralPath $ifeoRoot)) { return @() }
    Get-ChildItem -LiteralPath $ifeoRoot -ErrorAction SilentlyContinue | ForEach-Object {
        $image = $_
        Get-ChildItem -LiteralPath $image.PSPath -ErrorAction SilentlyContinue | ForEach-Object {
            try {
                $filter = Get-ItemProperty -LiteralPath $_.PSPath -ErrorAction SilentlyContinue
                $dbg = [string]$filter.Debugger
                if ($dbg -and $dbg.IndexOf($flag, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                    [void]$list.Add([pscustomobject]@{
                            Image          = $image.PSChildName
                            Filter         = $_.PSChildName
                            FilterFullPath = [string]$filter.FilterFullPath
                            Debugger       = $dbg
                        })
                }
            }
            catch { }
        }
    }
    return @($list.ToArray())
}

$entries = @(Get-AdminHelperIfeoEntries)
Write-Host '=== Admin helper IFEO (requireAdministrator) ==='
Write-Host ("Entries: {0}" -f $entries.Count)
foreach ($e in $entries) {
    Write-Host ("  {0}\{1}" -f $e.Image, $e.Filter)
    Write-Host ("    Path: {0}" -f $e.FilterFullPath)
    Write-Host ("    Debugger: {0}" -f $e.Debugger)
}

if ($Status) { exit 0 }

$cleared = 0
foreach ($e in $entries) {
    $filterKey = Join-Path $ifeoRoot (Join-Path $e.Image $e.Filter)
    if (Test-Path -LiteralPath $filterKey) {
        Remove-Item -LiteralPath $filterKey -Recurse -Force
        $cleared++
    }
    $imageKey = Join-Path $ifeoRoot $e.Image
    if (Test-Path -LiteralPath $imageKey) {
        $subs = @(Get-ChildItem -LiteralPath $imageKey -ErrorAction SilentlyContinue)
        $vals = @((Get-Item -LiteralPath $imageKey).GetValueNames() | Where-Object { $_ })
        $parentDbg = (Get-ItemProperty -LiteralPath $imageKey -Name Debugger -ErrorAction SilentlyContinue).Debugger
        if (-not $parentDbg -and $subs.Count -eq 0 -and ($vals.Count -eq 0 -or ($vals.Count -eq 1 -and $vals[0] -eq 'UseFilter'))) {
            Remove-Item -LiteralPath $imageKey -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}
Write-Host "Cleared $cleared Admin helper IFEO filter(s)."
exit 0
