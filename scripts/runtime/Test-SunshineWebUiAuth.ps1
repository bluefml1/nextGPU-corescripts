#Requires -Version 5.1
# Prints the HTTP status of Sunshine /api/apps using the shared Web UI credentials.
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
$code = & curl.exe -k --max-redirs 0 -u "${user}:${pass}" -s -o NUL -w '%{http_code}' --max-time 15 'https://localhost:47990/api/apps'
Write-Output $code
