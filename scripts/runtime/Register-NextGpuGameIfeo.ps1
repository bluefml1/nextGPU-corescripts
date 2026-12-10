#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Register or clear HKLM IFEO Debugger so Game.exe starts NextGPU.Launcher --play-elevated --wait.

.DESCRIPTION
  Windows appends the real exe path after the Debugger command line.
  NextGPU.Launcher NormalizeIfeoArgs turns that into --exe / --args for the pipe client.

  Prefer Sync-NextGpuGameIfeoFromAllowlist.ps1 to register all @ADMIN game EXEs from
  Sunshine resolved-appids.
#>
param(
    [Parameter(Mandatory)][string]$GameExe,
    [string]$LauncherExe = '',
    [switch]$Clear
)

$ErrorActionPreference = 'Stop'
$GameExe = $GameExe.Trim().Trim('"')
$name = [System.IO.Path]::GetFileName($GameExe)
if (-not $name) { throw 'GameExe required' }

function Resolve-NextGpuLauncherExe {
    param([string]$Override)
    if (-not [string]::IsNullOrWhiteSpace($Override) -and (Test-Path -LiteralPath $Override)) {
        return (Resolve-Path -LiteralPath $Override).Path
    }
    $candidates = @(
        (Join-Path $env:ProgramFiles 'NextGPU\Launcher\NextGPU.Launcher.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'NextGPU\Launcher\NextGPU.Launcher.exe'),
        (Join-Path $env:ProgramFiles 'NextGPU\NextGPU.Launcher.exe'),
        (Join-Path $PSScriptRoot '..\..\apps\NextGPU\publish\Launcher\NextGPU.Launcher.exe'),
        (Join-Path $PSScriptRoot '..\..\apps\NextGPU\NextGPU.Launcher\bin\Release\net8.0-windows\NextGPU.Launcher.exe')
    )
    foreach ($c in $candidates) {
        if ($c -and (Test-Path -LiteralPath $c)) {
            return (Resolve-Path -LiteralPath $c).Path
        }
    }
    return $null
}

$key = "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\$name"
if ($Clear) {
    if (Test-Path -LiteralPath $key) { Remove-Item -LiteralPath $key -Recurse -Force }
    Write-Host "Cleared IFEO for $name"
    exit 0
}

$LauncherExe = Resolve-NextGpuLauncherExe -Override $LauncherExe
if (-not $LauncherExe) {
    throw 'LauncherExe not found. Install NextGPU.Launcher under Program Files\NextGPU\Launcher or pass -LauncherExe.'
}

New-Item -Path $key -Force | Out-Null
$debugger = "`"$LauncherExe`" --play-elevated"
Set-ItemProperty -LiteralPath $key -Name Debugger -Value $debugger
Write-Host "IFEO $name -> $debugger"
Write-Host 'Note: Service Admin spawn must avoid IFEO recursion (NEXTGPU_ELEVATED_CHILD=1 is a marker; full bypass still phase 1d).'
