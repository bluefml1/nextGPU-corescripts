#Requires -Version 5.1
# Prints the HTTP status of Sunshine /api/apps using the per-host DPAPI Web UI secret.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security
$store = Join-Path $env:ProgramData 'nextGPU\sunshine-webui.cred'
if (-not (Test-Path -LiteralPath $store)) { Write-Output '000'; exit 0 }
$prot = [System.IO.File]::ReadAllBytes($store)
$plain = [System.Text.Encoding]::UTF8.GetString(
    [System.Security.Cryptography.ProtectedData]::Unprotect(
        $prot, $null, [System.Security.Cryptography.DataProtectionScope]::LocalMachine))
$lines = $plain -split "`n"
$user = $lines[0].Trim()
$pass = $lines[1].Trim()
$code = & curl.exe -k --max-redirs 0 -u "${user}:${pass}" -s -o NUL -w '%{http_code}' --max-time 15 'https://localhost:47990/api/apps'
Write-Output $code
