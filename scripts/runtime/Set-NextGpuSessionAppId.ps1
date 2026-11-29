#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Bind or clear the rental session AppID gate file.
#>
param(
    [int]$AppId = 0,
    [switch]$Clear,
    [switch]$Status
)

$dir = Join-Path $env:ProgramData 'nextGPU'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$path = Join-Path $dir 'session-appid.txt'

if ($Status) {
    if (Test-Path $path) { Write-Host (Get-Content -LiteralPath $path -Raw) } else { Write-Host '(unbound)' }
    exit 0
}
if ($Clear -or $AppId -eq 0) {
    Set-Content -LiteralPath $path -Value 'off' -Encoding ASCII
    Write-Host 'Session AppID unbound.'
    exit 0
}
Set-Content -LiteralPath $path -Value "$AppId" -Encoding ASCII
Write-Host "Session bound to AppID $AppId"
