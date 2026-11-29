#Requires -Version 5.1
<#
.SYNOPSIS
  Call a Sunshine HTTPS API with the per-host DPAPI Web UI credential.
#>
param(
    [Parameter(Mandatory)][string]$Path,
    [string]$Method = 'GET',
    [string]$Body = '',
    [string]$OutFile = ''
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security
$store = Join-Path $env:ProgramData 'nextGPU\sunshine-webui.cred'
$prot = [System.IO.File]::ReadAllBytes($store)
$plain = [System.Text.Encoding]::UTF8.GetString(
    [System.Security.Cryptography.ProtectedData]::Unprotect(
        $prot, $null, [System.Security.Cryptography.DataProtectionScope]::LocalMachine))
$lines = $plain -split "`n"
$user = $lines[0].Trim()
$pass = $lines[1].Trim()
$curl = @(
    '-k', '-u', "${user}:${pass}", '-X', $Method, '-s', '--max-time', '30',
    "https://localhost:47990$Path"
)
if ($Body) { $curl += @('-H', 'Content-Type: application/json', '-d', $Body) }
if ($OutFile) { $curl += @('-o', $OutFile) }
& curl.exe @curl
exit $LASTEXITCODE
