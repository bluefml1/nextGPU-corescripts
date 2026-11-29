#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Restore Sunshine Web UI credentials as a unique per-host secret (not a fleet password).
#>
param([switch]$AclOnly)

$lock = Join-Path (Split-Path $PSScriptRoot -Parent) 'runtime\Lock-SunshineSecurity.ps1'
if (-not (Test-Path -LiteralPath $lock)) { throw "Missing $lock" }
if ($AclOnly) { & $lock -AclOnly }
else { & $lock -RotateCredentials }
exit $LASTEXITCODE
