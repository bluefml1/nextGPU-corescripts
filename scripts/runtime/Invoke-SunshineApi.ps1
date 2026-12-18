#Requires -Version 5.1
<#
.SYNOPSIS
  Call a Sunshine HTTPS API with the shared Web UI credentials (bluefml1 / letmeinpls).
#>
param(
    [Parameter(Mandatory)][string]$Path,
    [string]$Method = 'GET',
    [string]$Body = '',
    [string]$OutFile = ''
)
$ErrorActionPreference = 'Stop'
$user = 'bluefml1'
$pass = 'letmeinpls'
$store = Join-Path $env:ProgramData 'nextGPU\sunshine-webui.cred'
if (Test-Path -LiteralPath $store) {
    try {
        Add-Type -AssemblyName System.Security
        $prot = [System.IO.File]::ReadAllBytes($store)
        $plain = [System.Text.Encoding]::UTF8.GetString(
            [System.Security.Cryptography.ProtectedData]::Unprotect(
                $prot, $null, [System.Security.Cryptography.DataProtectionScope]::LocalMachine))
        $lines = $plain -split "`n"
        if ($lines.Count -ge 2 -and $lines[0].Trim() -and $lines[1].Trim()) {
            $user = $lines[0].Trim()
            $pass = $lines[1].Trim()
        }
    }
    catch { }
}
$curl = @(
    '-k', '-u', "${user}:${pass}", '-X', $Method, '-s', '--max-time', '30',
    "https://localhost:47990$Path"
)
if ($Body) { $curl += @('-H', 'Content-Type: application/json', '-d', $Body) }
if ($OutFile) { $curl += @('-o', $OutFile) }
& curl.exe @curl
exit $LASTEXITCODE
