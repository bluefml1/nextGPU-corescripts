#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Register or clear HKLM IFEO Debugger so Game.exe starts NextGPU.Launcher --play-elevated.
#>
param(
    [Parameter(Mandatory)][string]$GameExe,
    [string]$LauncherExe = '',
    [switch]$Clear
)

$ErrorActionPreference = 'Stop'
$GameExe = $GameExe.Trim('"')
$name = [System.IO.Path]::GetFileName($GameExe)
if (-not $name) { throw 'GameExe required' }

$key = "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\$name"
if ($Clear) {
    if (Test-Path $key) { Remove-Item -LiteralPath $key -Recurse -Force }
    Write-Host "Cleared IFEO for $name"
    exit 0
}

if (-not $LauncherExe) {
    $candidates = @(
        (Join-Path ${env:ProgramFiles} 'NextGPU\NextGPU.Launcher.exe'),
        (Join-Path $PSScriptRoot '..\..\apps\NextGPU\NextGPU.Launcher\bin\Release\net8.0-windows\NextGPU.Launcher.exe')
    )
    $LauncherExe = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $LauncherExe) { throw 'LauncherExe not found. Pass -LauncherExe.' }

New-Item -Path $key -Force | Out-Null
$debugger = "`"$LauncherExe`" --play-elevated"
Set-ItemProperty -LiteralPath $key -Name Debugger -Value $debugger
Write-Host "IFEO $name -> $debugger"
Write-Host 'Service/Admin child should set NEXTGPU_ELEVATED_CHILD=1 (launcher does) so operators can exclude recursion if a filter is added.'
