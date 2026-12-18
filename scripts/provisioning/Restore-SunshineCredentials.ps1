#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Restore Sunshine Web UI credentials to the shared fleet password (bluefml1 / letmeinpls).
#>
param([switch]$AclOnly)

$lock = Join-Path (Split-Path $PSScriptRoot -Parent) 'runtime\Lock-SunshineSecurity.ps1'
if (-not (Test-Path -LiteralPath $lock)) { throw "Missing $lock" }
if ($AclOnly) { & $lock -AclOnly }
else { & $lock -RotateCredentials }
exit $LASTEXITCODE
