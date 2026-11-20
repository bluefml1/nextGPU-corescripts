#Requires -Version 5.1
<#
.SYNOPSIS
    Save the machine TURN server (machine-profile.json) and apply it to Moonlight Web config.json.
.DESCRIPTION
    Rewrites webrtc.ice_servers[0].urls in moonlight-web\server\config.json to
    stun:<host>:3478 and turn:<host>:3478. Username/credential are left unchanged.
    Restarts moonlight-web when the file changed (unless -NoRestart).
.PARAMETER TurnServer
    Optional. Bare name (turn-sg-01 -> turn-sg-01.next-gpu.com) or full host. When set, it is saved
    to machine-profile.json; otherwise the saved value is used.
.OUTPUTS
    Exit 0 = OK (unchanged/updated/saved), 2 = TURN server not configured, 1 = other error.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\provisioning\Set-MoonlightTurnServer.ps1 -TurnServer turn-sg-01
#>
[CmdletBinding()]
param(
    [string]$RepoRoot = '',
    [string]$TurnServer = '',
    [switch]$NoRestart
)

$ErrorActionPreference = 'Stop'
$script:TurnPort = 3478
$script:MoonlightService = 'moonlight-web'

function Resolve-RepoRootPath {
    param([string]$Override)
    if (-not [string]::IsNullOrWhiteSpace($Override)) { return $Override.TrimEnd('\') }
    if ($env:NEXTGPU_REPO_ROOT) { return $env:NEXTGPU_REPO_ROOT.TrimEnd('\') }
    return (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
}

try {
    . (Join-Path $PSScriptRoot 'MachineProfile.ps1')
    $repo = Resolve-RepoRootPath -Override $RepoRoot

    if (-not [string]::IsNullOrWhiteSpace($TurnServer)) {
        $turnHost = Set-NextGpuTurnServer -RepoRoot $repo -Server $TurnServer
        Write-Host "[*] TURN server saved to machine-profile.json: $turnHost"
    }
    else {
        $saved = Get-NextGpuTurnServer -RepoRoot $repo
        if ([string]::IsNullOrWhiteSpace($saved)) {
            Write-Host '[!] TURN server not set. Run scripts\provisioning\Set-MoonlightTurnServer.ps1 -TurnServer <name>' -ForegroundColor Red
            exit 2
        }
        $turnHost = ConvertTo-NextGpuTurnHost -Value $saved
    }

    $configPath = Join-Path $repo 'moonlight-web\server\config.json'
    if (-not (Test-Path -LiteralPath $configPath)) {
        Write-Host "[*] TURN server $turnHost saved (config.json missing at $configPath)."
        exit 0
    }

    $config = Get-Content -LiteralPath $configPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $desiredUrls = @("stun:$($turnHost):$($script:TurnPort)", "turn:$($turnHost):$($script:TurnPort)")

    if ($null -eq $config.webrtc) {
        $config | Add-Member -NotePropertyName webrtc -NotePropertyValue ([PSCustomObject]@{}) -Force
    }
    $iceServers = @($config.webrtc.ice_servers | Where-Object { $null -ne $_ })
    if ($iceServers.Count -eq 0) {
        Write-Host '[WARN] config.json has no webrtc.ice_servers entry; adding one without credentials.' -ForegroundColor Yellow
        $iceServers = @([PSCustomObject]@{ urls = @() })
    }

    $currentUrls = @($iceServers[0].urls | Where-Object { $null -ne $_ } | ForEach-Object { [string]$_ })
    if (($currentUrls -join '|') -eq ($desiredUrls -join '|')) {
        Write-Host "[*] TURN server unchanged: $turnHost"
        exit 0
    }

    $iceServers[0] | Add-Member -NotePropertyName urls -NotePropertyValue $desiredUrls -Force
    $config.webrtc | Add-Member -NotePropertyName ice_servers -NotePropertyValue ([object[]]$iceServers) -Force

    $json = $config | ConvertTo-Json -Depth 20
    [System.IO.File]::WriteAllText($configPath, $json, (New-Object System.Text.UTF8Encoding $false))
    Write-Host "[+] TURN server updated in config.json: $turnHost (was: $($currentUrls -join ', '))"

    if (-not $NoRestart) {
        $svc = Get-Service -Name $script:MoonlightService -ErrorAction SilentlyContinue
        if ($svc) {
            Write-Host "[*] Restarting $($script:MoonlightService) to apply TURN server..."
            Restart-Service -Name $script:MoonlightService -Force
        }
        else {
            Write-Host "[WARN] $($script:MoonlightService) service not found; restart skipped." -ForegroundColor Yellow
        }
    }
    exit 0
}
catch {
    Write-Host "[ERROR] Set-MoonlightTurnServer failed: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
