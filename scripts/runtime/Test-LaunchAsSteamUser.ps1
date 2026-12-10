#Requires -Version 5.1
<#
.SYNOPSIS
  Smoke-test NextGPUService op launch-as-steam-user via named pipe.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File .\Test-LaunchAsSteamUser.ps1
  powershell -NoProfile -ExecutionPolicy Bypass -File .\Test-LaunchAsSteamUser.ps1 -AppId 1832812126
#>
param(
    [int]$AppId = 1832812126,
    [string]$PipeName = 'NextGPUControl',
    [int]$TimeoutMs = 90000
)

$ErrorActionPreference = 'Stop'

function Send-NextGpuPipe {
    param([hashtable]$Request, [int]$TimeoutMs = 30000)
    $json = $Request | ConvertTo-Json -Compress
    $bytes = [Text.Encoding]::UTF8.GetBytes($json)
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream(
        '.', $PipeName, [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::Asynchronous)
    $pipe.Connect($TimeoutMs)
    try {
        $pipe.Write([BitConverter]::GetBytes($bytes.Length), 0, 4)
        $pipe.Write($bytes, 0, $bytes.Length)
        $pipe.WaitForPipeDrain()
        $lenBuf = New-Object byte[] 4
        if ($pipe.Read($lenBuf, 0, 4) -lt 4) { throw 'short length header' }
        $len = [BitConverter]::ToUInt32($lenBuf, 0)
        $buf = New-Object byte[] $len
        $total = 0
        while ($total -lt $len) {
            $r = $pipe.Read($buf, $total, $len - $total)
            if ($r -eq 0) { break }
            $total += $r
        }
        return [Text.Encoding]::UTF8.GetString($buf, 0, $total)
    }
    finally {
        $pipe.Dispose()
    }
}

Write-Host '=== ping ==='
$ping = Send-NextGpuPipe @{ version = 1; op = 'ping' } -TimeoutMs 5000
Write-Host $ping
if (($ping | ConvertFrom-Json).ok -ne $true) { throw 'ping failed' }

Write-Host "=== launch-as-steam-user appID=$AppId ==="
# Restricted callers (non-admin Authority) must use AppID; free exe override is privileged-only.
# launchGame.ps1 runs as SYSTEM and can pass exe=steam.exe directly.
$respJson = Send-NextGpuPipe @{
    version = 1
    op      = 'launch-as-steam-user'
    appID   = $AppId
} -TimeoutMs $TimeoutMs
Write-Host $respJson
$resp = $respJson | ConvertFrom-Json
if ($resp.ok -ne $true) {
    throw "launch-as-steam-user failed: $($resp.error)"
}

Write-Host "OK pid=$($resp.pid) — check NextGPUService.log for LogonUser=nextGPU-steam"
Write-Host '    and launcher.log for CreateProcessWithLogonW user=.\nextGPU-steam'
