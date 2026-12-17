#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Register or clear a path-filtered IFEO Debugger for Steam\bin\SteamService.exe.

.DESCRIPTION
  Steam as nextGPU-steam must not launch the Admin-manifest bin\SteamService.exe
  (UAC deny shows "administrator has blocked this program"). The filtered Debugger
  starts NextGPU.Launcher --ensure-steam-client-service, which asks NextGPUService
  to repair Steam Client Service as LocalSystem.

  Do not put Debugger on the unfiltered SteamService.exe key. The running service
  image is also named steamservice.exe under Common Files\Steam.
#>
[CmdletBinding()]
param(
    [switch]$Apply,
    [switch]$Clear,
    [switch]$Status,
    [string]$LauncherExe = ''
)

$ErrorActionPreference = 'Stop'
if (-not $Apply -and -not $Clear -and -not $Status) { $Status = $true }

$ifeoRoot = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options'
$imageName = 'SteamService.exe'
$imageKey = Join-Path $ifeoRoot $imageName
$filterName = 'NextGPUSteamBin'
$filterKey = Join-Path $imageKey $filterName
$binPath = 'C:\Program Files (x86)\Steam\bin\SteamService.exe'
$debuggerFlag = '--ensure-steam-client-service'

function Resolve-NextGpuLauncherExe {
    param([string]$Override)
    if (-not [string]::IsNullOrWhiteSpace($Override) -and (Test-Path -LiteralPath $Override)) {
        return (Resolve-Path -LiteralPath $Override).Path
    }
    $candidates = @(
        (Join-Path $env:ProgramFiles 'NextGPU\Launcher\NextGPU.Launcher.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'NextGPU\Launcher\NextGPU.Launcher.exe'),
        (Join-Path $env:ProgramFiles 'NextGPU\NextGPU.Launcher.exe'),
        (Join-Path $PSScriptRoot '..\..\apps\NextGPU\publish\Launcher\NextGPU.Launcher.exe')
    )
    foreach ($c in $candidates) {
        if ($c -and (Test-Path -LiteralPath $c)) {
            return (Resolve-Path -LiteralPath $c).Path
        }
    }
    return $null
}

function Get-SteamServiceIfeoStatus {
    $parentDbg = $null
    $useFilter = $null
    $filterPath = $null
    $filterDbg = $null
    if (Test-Path -LiteralPath $imageKey) {
        $parent = Get-ItemProperty -LiteralPath $imageKey -ErrorAction SilentlyContinue
        $parentDbg = $parent.Debugger
        $useFilter = $parent.UseFilter
    }
    if (Test-Path -LiteralPath $filterKey) {
        $filter = Get-ItemProperty -LiteralPath $filterKey -ErrorAction SilentlyContinue
        $filterPath = $filter.FilterFullPath
        $filterDbg = $filter.Debugger
    }
    [pscustomobject]@{
        ParentDebugger = $parentDbg
        UseFilter      = $useFilter
        FilterFullPath = $filterPath
        FilterDebugger = $filterDbg
    }
}

if ($Status) {
    $s = Get-SteamServiceIfeoStatus
    Write-Host '=== SteamService IFEO (bin path filter) ==='
    Write-Host ("Parent Debugger: {0}" -f $(if ($s.ParentDebugger) { $s.ParentDebugger } else { '(none)' }))
    Write-Host ("UseFilter: {0}" -f $(if ($null -ne $s.UseFilter) { $s.UseFilter } else { '(unset)' }))
    Write-Host ("FilterFullPath: {0}" -f $(if ($s.FilterFullPath) { $s.FilterFullPath } else { '(unset)' }))
    Write-Host ("Filter Debugger: {0}" -f $(if ($s.FilterDebugger) { $s.FilterDebugger } else { '(unset)' }))
    if ($s.ParentDebugger) {
        Write-Host 'WARN: unfiltered Debugger is set on SteamService.exe; service start may be redirected.' -ForegroundColor Yellow
    }
    exit 0
}

if ($Clear) {
    if (Test-Path -LiteralPath $filterKey) {
        Remove-Item -LiteralPath $filterKey -Recurse -Force
        Write-Host "Cleared SteamService IFEO filter $filterName"
    }
    else {
        Write-Host 'SteamService IFEO filter already absent.'
    }
    if (Test-Path -LiteralPath $imageKey) {
        $parentDbg = (Get-ItemProperty -LiteralPath $imageKey -Name Debugger -ErrorAction SilentlyContinue).Debugger
        if ($parentDbg -and ($parentDbg -match 'NextGPU\.Launcher' -or $parentDbg -match $debuggerFlag)) {
            Remove-ItemProperty -LiteralPath $imageKey -Name Debugger -ErrorAction SilentlyContinue
            Write-Host 'Removed unfiltered SteamService.exe Debugger'
        }
        $subs = @(Get-ChildItem -LiteralPath $imageKey -ErrorAction SilentlyContinue)
        $vals = @((Get-Item -LiteralPath $imageKey).GetValueNames() | Where-Object { $_ })
        if ($subs.Count -eq 0 -and ($vals.Count -eq 0 -or ($vals.Count -eq 1 -and $vals[0] -eq 'UseFilter'))) {
            Remove-Item -LiteralPath $imageKey -Recurse -Force -ErrorAction SilentlyContinue
            Write-Host 'Removed empty SteamService.exe IFEO key'
        }
    }
    exit 0
}

$launcher = Resolve-NextGpuLauncherExe -Override $LauncherExe
if (-not $launcher) {
    throw 'NextGPU.Launcher.exe not found. Install Launcher under Program Files\NextGPU\Launcher or pass -LauncherExe.'
}

if (-not (Test-Path -LiteralPath $ifeoRoot)) {
    New-Item -Path $ifeoRoot -Force | Out-Null
}
if (-not (Test-Path -LiteralPath $imageKey)) {
    New-Item -Path $imageKey -Force | Out-Null
}

# Never leave a Debugger on the unfiltered image key.
$parentDbg = (Get-ItemProperty -LiteralPath $imageKey -Name Debugger -ErrorAction SilentlyContinue).Debugger
if ($parentDbg) {
    Remove-ItemProperty -LiteralPath $imageKey -Name Debugger -ErrorAction SilentlyContinue
    Write-Host "Removed unfiltered SteamService.exe Debugger: $parentDbg"
}

Set-ItemProperty -LiteralPath $imageKey -Name UseFilter -Value 1 -Type DWord -Force
if (-not (Test-Path -LiteralPath $filterKey)) {
    New-Item -Path $filterKey -Force | Out-Null
}
$debugger = "`"$launcher`" $debuggerFlag"
Set-ItemProperty -LiteralPath $filterKey -Name FilterFullPath -Value $binPath -Type String -Force
Set-ItemProperty -LiteralPath $filterKey -Name Debugger -Value $debugger -Type String -Force
Write-Host "SteamService IFEO $binPath -> $debugger"
exit 0
