#Requires -Version 5.1
<#
.SYNOPSIS
    Read/write machine-profile.json (repo root) for per-host provisioning options.
#>

function Get-NextGpuMachineProfilePath {
    param([string]$RepoRoot)

    if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
        throw 'RepoRoot is required.'
    }

    return Join-Path $RepoRoot.TrimEnd('\') 'machine-profile.json'
}

function Get-NextGpuVddEnabled {
    param([string]$RepoRoot)

    $path = Get-NextGpuMachineProfilePath -RepoRoot $RepoRoot
    if (-not (Test-Path -LiteralPath $path)) {
        return $true
    }

    try {
        $raw = Get-Content -LiteralPath $path -Raw -ErrorAction Stop
        if ([string]::IsNullOrWhiteSpace($raw)) {
            return $true
        }

        $profile = $raw | ConvertFrom-Json
        if ($null -eq $profile.vdd) {
            return $true
        }

        return [bool]$profile.vdd.enabled
    }
    catch {
        Write-Warning "Could not read machine profile at $path; defaulting VDD to enabled. $($_.Exception.Message)"
        return $true
    }
}

function Set-NextGpuMachineProfileValue {
    param(
        [string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$Key,
        $Value
    )

    $path = Get-NextGpuMachineProfilePath -RepoRoot $RepoRoot
    $profile = [ordered]@{}

    if (Test-Path -LiteralPath $path) {
        try {
            $existing = Get-Content -LiteralPath $path -Raw -ErrorAction Stop | ConvertFrom-Json
            if ($null -ne $existing) {
                foreach ($prop in $existing.PSObject.Properties) {
                    $profile[$prop.Name] = $prop.Value
                }
            }
        }
        catch {
            Write-Warning "Could not merge existing machine profile; overwriting. $($_.Exception.Message)"
        }
    }

    $profile[$Key] = $Value
    $json = ($profile | ConvertTo-Json -Depth 5)
    [System.IO.File]::WriteAllText($path, $json + "`r`n", [Text.UTF8Encoding]::new($false))
}

function Set-NextGpuVddEnabled {
    param(
        [string]$RepoRoot,
        [bool]$Enabled
    )

    Set-NextGpuMachineProfileValue -RepoRoot $RepoRoot -Key 'vdd' -Value ([ordered]@{ enabled = $Enabled })
}

$script:NextGpuTurnRootDomain = 'next-gpu.com'

function ConvertTo-NextGpuTurnHost {
    <#
    .SYNOPSIS
        Normalize a TURN server entry to a host name.
        "turn-sg-01" -> "turn-sg-01.next-gpu.com"; "TURN:Turn.Example.com:3478" -> "turn.example.com".
    #>
    param([string]$Value)

    if ([string]::IsNullOrWhiteSpace($Value)) {
        throw 'TURN server is empty.'
    }

    $v = $Value.Trim().ToLowerInvariant()
    $v = $v -replace '^(turns?|stun):(//)?', ''
    $v = $v -replace ':\d+$', ''
    $v = $v.TrimEnd('.')

    $label = '[a-z0-9]([a-z0-9-]*[a-z0-9])?'
    if ($v -notmatch "^$label(\.$label)*$") {
        throw "Invalid TURN server '$Value'. Use a name like turn-sg-01 or a host like turn.example.com."
    }

    if ($v -notmatch '\.') {
        $v = "$v.$($script:NextGpuTurnRootDomain)"
    }
    return $v
}

function Get-NextGpuTurnServer {
    param([string]$RepoRoot)

    $path = Get-NextGpuMachineProfilePath -RepoRoot $RepoRoot
    if (-not (Test-Path -LiteralPath $path)) {
        return $null
    }

    try {
        $raw = Get-Content -LiteralPath $path -Raw -ErrorAction Stop
        if ([string]::IsNullOrWhiteSpace($raw)) {
            return $null
        }
        $profile = $raw | ConvertFrom-Json
        if ($null -eq $profile.turn -or [string]::IsNullOrWhiteSpace([string]$profile.turn.server)) {
            return $null
        }
        return ([string]$profile.turn.server).Trim()
    }
    catch {
        Write-Warning "Could not read TURN server from machine profile at $path. $($_.Exception.Message)"
        return $null
    }
}

function Set-NextGpuTurnServer {
    param(
        [string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$Server
    )

    $turnHost = ConvertTo-NextGpuTurnHost -Value $Server
    Set-NextGpuMachineProfileValue -RepoRoot $RepoRoot -Key 'turn' -Value ([ordered]@{ server = $turnHost })
    return $turnHost
}
