#Requires -Version 5.1
<#
.SYNOPSIS
  Ops / tooling: call NextGPU Service ensure-game-prereqs for an AppID or install directory.

.EXAMPLE
  .\Ensure-NextGpuGamePrereqs.ps1 -AppId 1144201 -InstallDirectory 'D:\SteamLibrary\steamapps\common\Ready Or Not'
#>
param(
    [int]$AppId = 0,
    [string]$InstallDirectory = '',
    [int]$TimeoutMs = 2700000
)

$ErrorActionPreference = 'Stop'
$PipeName = 'NextGPUControl'

if ($AppId -le 0 -and [string]::IsNullOrWhiteSpace($InstallDirectory)) {
    throw 'Specify -AppId and/or -InstallDirectory'
}

$request = @{
    version    = 1
    op         = 'ensure-game-prereqs'
    appID      = $AppId
    workingDir = $InstallDirectory
    installDir = $InstallDirectory
}
$requestJson = $request | ConvertTo-Json -Compress
$requestBytes = [Text.Encoding]::UTF8.GetBytes($requestJson)

$pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', $PipeName, [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::Asynchronous)
$deadline = [datetime]::UtcNow.AddMilliseconds([Math]::Max($TimeoutMs, 1))
$connected = $false
while ([datetime]::UtcNow -lt $deadline) {
    try {
        $pipe.Connect([Math]::Min(5000, [int]($deadline - [datetime]::UtcNow).TotalMilliseconds))
        $connected = $true
        break
    }
    catch {
        try { $pipe.Dispose() } catch { }
        $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', $PipeName, [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::Asynchronous)
        Start-Sleep -Milliseconds 500
    }
}
if (-not $connected) { throw "Failed to connect to pipe $PipeName" }

try {
    $pipe.Write([BitConverter]::GetBytes($requestBytes.Length), 0, 4)
    $pipe.Write($requestBytes, 0, $requestBytes.Length)
    $pipe.WaitForPipeDrain()

    $lenBuf = New-Object byte[] 4
    if ($pipe.Read($lenBuf, 0, 4) -lt 4) { throw 'short length header' }
    $len = [BitConverter]::ToUInt32($lenBuf, 0)
    $respBuf = New-Object byte[] $len
    $total = 0
    while ($total -lt $len) {
        $r = $pipe.Read($respBuf, $total, $len - $total)
        if ($r -eq 0) { break }
        $total += $r
    }
    $resp = ([Text.Encoding]::UTF8.GetString($respBuf, 0, $total) | ConvertFrom-Json)
    $resp | ConvertTo-Json -Depth 5
    if ($resp.ok -ne $true) { exit 1 }
}
finally {
    $pipe.Dispose()
}

Write-Host 'Status file: %ProgramData%\nextGPU\prereq-status.json'
Write-Host 'Log: %ProgramData%\nextGPU\logs\game-prereqs.log'
exit 0
