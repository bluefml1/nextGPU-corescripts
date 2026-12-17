#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Register HKLM IFEO Debuggers for non-Steam @ADMIN / runAsAdmin game EXEs from Sunshine resolved-appids.
  Steam titles are skipped (early Service ensure-game-prereqs + normal steam-user Play — no IFEO).

.DESCRIPTION
  Source of truth: %ProgramFiles%\Sunshine\config\resolved-appids.txt (same as NextGPUService allowlist).
  Skips steam.exe, Playnite UI, shells, and NextGPU.Launcher — IFEO is for game EXEs only.
  Ops UI: Security → Steam → "2.7 Register IFEO from allowlist".

  Clear: remove all IFEO keys whose Debugger points at NextGPU.Launcher / --play-elevated.
  Status: list those keys + show which allowlisted Admin EXEs would be registered.
#>
[CmdletBinding(DefaultParameterSetName = 'Apply')]
param(
    [Parameter(ParameterSetName = 'Apply')]
    [switch]$Apply,

    [Parameter(ParameterSetName = 'Clear')]
    [switch]$Clear,

    [Parameter(ParameterSetName = 'Status')]
    [switch]$Status,

    [string]$ResolvedAppIdsPath = '',
    [string]$LauncherExe = '',
    [switch]$WhatIf
)

$ErrorActionPreference = 'Stop'

if (-not $Apply -and -not $Clear -and -not $Status) {
    $Apply = $true
}

$registerScript = Join-Path $PSScriptRoot 'Register-NextGpuGameIfeo.ps1'
if (-not (Test-Path -LiteralPath $registerScript)) {
    throw "Missing $registerScript"
}

function Resolve-LauncherPath {
    param([string]$Override)
    if (-not [string]::IsNullOrWhiteSpace($Override) -and (Test-Path -LiteralPath $Override)) {
        return (Resolve-Path -LiteralPath $Override).Path
    }
    $candidates = @(
        (Join-Path $env:ProgramFiles 'NextGPU\Launcher\NextGPU.Launcher.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'NextGPU\Launcher\NextGPU.Launcher.exe'),
        (Join-Path $env:ProgramFiles 'NextGPU\NextGPU.Launcher.exe')
    )
    foreach ($c in $candidates) {
        if ($c -and (Test-Path -LiteralPath $c)) {
            return (Resolve-Path -LiteralPath $c).Path
        }
    }
    return $null
}

function Get-ResolvedAppIdsPath {
    param([string]$Override)
    if (-not [string]::IsNullOrWhiteSpace($Override) -and (Test-Path -LiteralPath $Override)) {
        return $Override
    }
    $default = Join-Path ${env:ProgramFiles} 'Sunshine\config\resolved-appids.txt'
    if (Test-Path -LiteralPath $default) { return $default }
    $pf86 = Join-Path ${env:ProgramFiles(x86)} 'Sunshine\config\resolved-appids.txt'
    if (Test-Path -LiteralPath $pf86) { return $pf86 }
    return $null
}

function Test-SkipIfeoExe {
    param([string]$ExePath)
    $leaf = [IO.Path]::GetFileName($ExePath)
    if ([string]::IsNullOrWhiteSpace($leaf)) { return $true }
    $skip = @(
        'steam.exe', 'steamwebhelper.exe',
        'Playnite.DesktopApp.exe', 'Playnite.FullscreenApp.exe',
        'NextGPU.Launcher.exe', 'NextGPUService.exe',
        'cmd.exe', 'powershell.exe', 'pwsh.exe', 'conhost.exe'
    )
    foreach ($s in $skip) {
        if ($leaf -ieq $s) { return $true }
    }
    return $false
}

function Test-SkipInstallDirGameExe {
    param([string]$Leaf)
    if ([string]::IsNullOrWhiteSpace($Leaf)) { return $true }
    $skipPatterns = @(
        '(?i)^UnityCrashHandler',
        '(?i)^CrashReport',
        '(?i)^crashpad',
        '(?i)^uninstall',
        '(?i)^vcredist',
        '(?i)^vc_redist',
        '(?i)^dxsetup',
        '(?i)^DirectX',
        '(?i)^redistributable',
        '(?i)^install',
        '(?i)^setup',
        '(?i)^launcher\.exe$',
        '(?i)^steam\.exe$'
    )
    foreach ($p in $skipPatterns) {
        if ($Leaf -match $p) { return $true }
    }
    return $false
}

function Resolve-GameExesFromInstallDir {
    param(
        [string]$InstallDir,
        [string]$AppId
    )
    if ([string]::IsNullOrWhiteSpace($InstallDir) -or -not (Test-Path -LiteralPath $InstallDir)) {
        return @()
    }

    $dirName = [IO.Path]::GetFileName($InstallDir.TrimEnd('\', '/'))
    $exes = @(Get-ChildItem -LiteralPath $InstallDir -Filter '*.exe' -File -ErrorAction SilentlyContinue)
    if ($exes.Count -eq 0) {
        # one level down (some Steam titles nest the binary)
        $exes = @(Get-ChildItem -LiteralPath $InstallDir -Filter '*.exe' -File -Recurse -Depth 1 -ErrorAction SilentlyContinue)
    }

    $candidates = New-Object System.Collections.ArrayList
    foreach ($f in $exes) {
        if (Test-SkipInstallDirGameExe -Leaf $f.Name) { continue }
        if (Test-SkipIfeoExe -ExePath $f.FullName) { continue }
        [void]$candidates.Add($f.FullName)
    }
    if ($candidates.Count -eq 0) { return @() }

    # Prefer EXE whose name matches the install folder (TaskbarHero → TaskBarHero.exe)
    $arr = @($candidates.ToArray())
    $preferred = @($arr | Where-Object {
            [IO.Path]::GetFileNameWithoutExtension($_) -ieq $dirName
        })
    if ($preferred.Count -gt 0) {
        return $preferred
    }

    # Prefer largest remaining EXE (usually the game binary)
    $ranked = @(
        $arr |
            Sort-Object { (Get-Item -LiteralPath $_).Length } -Descending
    )
    return @($ranked[0])
}

function Get-AdminGameExesFromResolvedAppIds {
    param([string]$Path)

    $results = New-Object System.Collections.ArrayList
    $section = ''
    foreach ($raw in Get-Content -LiteralPath $Path -Encoding UTF8) {
        $line = $raw.Trim()
        if ([string]::IsNullOrWhiteSpace($line) -or $line.StartsWith('#')) { continue }
        # Export uses "Steam:" / "Epic:" as well as "[Steam]"
        if ($line -match '^\[(.+)\]\s*$') {
            $section = $Matches[1].Trim()
            continue
        }
        if ($line -match '^(Steam|Epic|Desktop)\s*:\s*$') {
            $section = $Matches[1].Trim()
            continue
        }

        $colonIdx = $line.IndexOf(':')
        if ($colonIdx -lt 0) { continue }
        $appId = $line.Substring(0, $colonIdx).Trim()
        if ($appId -notmatch '^\d+$') { continue }
        $after = $line.Substring($colonIdx + 1).Trim()

        $launchPath = $after
        $installDir = $null
        $pipeIdx = $after.IndexOf('|')
        if ($pipeIdx -ge 0) {
            $launchPath = $after.Substring(0, $pipeIdx).Trim()
            $installDir = $after.Substring($pipeIdx + 1).Trim().Trim('"')
        }

        # Steam Play uses early ensure-game-prereqs — do not IFEO Steam game EXEs.
        if ($section -match '(?i)^Steam$') { continue }
        if ($launchPath -match '(?i)steam\.exe' -and $launchPath -match '(?i)-applaunch') { continue }

        $isAdmin = $launchPath -match '(?i)\s@ADMIN\b'
        if (-not $isAdmin) { continue }

        $clean = [regex]::Replace($launchPath, '(?i)\s@ADMIN\b', ' ').Trim()
        while ($clean.Contains('  ')) { $clean = $clean.Replace('  ', ' ') }

        $exePath = $null
        if ($clean.StartsWith('&')) {
            $rest = $clean.Substring(1).TrimStart()
            if ($rest.StartsWith('"')) {
                $end = $rest.IndexOf('"', 1)
                if ($end -gt 0) { $exePath = $rest.Substring(1, $end - 1) }
            }
            else {
                $sp = $rest.IndexOf(' ')
                $exePath = if ($sp -gt 0) { $rest.Substring(0, $sp) } else { $rest }
            }
        }
        elseif ($clean.StartsWith('"')) {
            $end = $clean.IndexOf('"', 1)
            if ($end -gt 0) { $exePath = $clean.Substring(1, $end - 1) }
        }
        else {
            $sp = $clean.IndexOf(' ')
            $exePath = if ($sp -gt 0) { $clean.Substring(0, $sp) } else { $clean }
        }

        $gameExes = New-Object System.Collections.ArrayList
        if (-not [string]::IsNullOrWhiteSpace($exePath) -and -not (Test-SkipIfeoExe -ExePath $exePath)) {
            [void]$gameExes.Add($exePath)
        }
        elseif (-not [string]::IsNullOrWhiteSpace($installDir)) {
            Write-Host ("SKIP launch EXE (launcher/shell) — resolve from install dir: appId={0} exe={1} dir={2}" -f $appId, $exePath, $installDir) -ForegroundColor Yellow
            foreach ($g in @(Resolve-GameExesFromInstallDir -InstallDir $installDir -AppId $appId)) {
                [void]$gameExes.Add($g)
            }
            if ($gameExes.Count -eq 0) {
                Write-Host ("  WARN: no game EXE found under {0}" -f $installDir) -ForegroundColor Yellow
            }
        }
        else {
            if (-not [string]::IsNullOrWhiteSpace($exePath) -and (Test-SkipIfeoExe -ExePath $exePath)) {
                Write-Host ("SKIP (not a game EXE for IFEO, no | install dir): appId={0} exe={1}" -f $appId, $exePath) -ForegroundColor Yellow
            }
            continue
        }

        foreach ($gExe in @($gameExes.ToArray())) {
            [void]$results.Add([pscustomobject]@{
                    AppId   = $appId
                    Section = $section
                    Exe     = $gExe
                    Leaf    = [IO.Path]::GetFileName($gExe)
                    Exists  = (Test-Path -LiteralPath $gExe)
                })
        }
    }
    return @($results.ToArray())
}

function Get-NextGpuIfeoEntries {
    $ifeoRoot = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options'
    $list = New-Object System.Collections.ArrayList
    if (-not (Test-Path -LiteralPath $ifeoRoot)) { return @() }
    Get-ChildItem -LiteralPath $ifeoRoot -ErrorAction SilentlyContinue | ForEach-Object {
        try {
            $dbg = (Get-ItemProperty -LiteralPath $_.PSPath -Name Debugger -ErrorAction SilentlyContinue).Debugger
            # SteamService.exe uses a path-filtered helper Debugger, not game elevate.
            if ($_.PSChildName -ieq 'SteamService.exe') { continue }
            if ($dbg -and ($dbg -match 'NextGPU\.Launcher' -or $dbg -match '--play-elevated')) {
                [void]$list.Add([pscustomobject]@{
                        Name     = $_.PSChildName
                        Debugger = [string]$dbg
                    })
            }
        }
        catch { }
    }
    return @($list.ToArray())
}

$launcher = Resolve-LauncherPath -Override $LauncherExe
$resolvedPath = Get-ResolvedAppIdsPath -Override $ResolvedAppIdsPath

Write-Host '=== NextGPU IFEO ↔ allowlist ==='
Write-Host ("Launcher: {0}" -f $(if ($launcher) { $launcher } else { '(missing)' }))
Write-Host ("resolved-appids: {0}" -f $(if ($resolvedPath) { $resolvedPath } else { '(missing)' }))

if ($Status -or $Apply) {
    if (-not $resolvedPath) {
        throw 'resolved-appids.txt not found. Export Sunshine apps (Playnite/Bypass) so Service allowlist exists.'
    }
    $admins = @(Get-AdminGameExesFromResolvedAppIds -Path $resolvedPath)
    Write-Host ("@ADMIN game EXE candidates: {0}" -f $admins.Count)
    # Use ArrayList — Windows PowerShell @($List[object]) throws "Argument types do not match"
    $byLeaf = @{}
    foreach ($a in $admins) {
        $key = $a.Leaf.ToLowerInvariant()
        if (-not $byLeaf.ContainsKey($key)) {
            $byLeaf[$key] = New-Object System.Collections.ArrayList
        }
        [void]$byLeaf[$key].Add($a)
        $exist = if ($a.Exists) { 'OK' } else { 'MISSING' }
        Write-Host ("  [{0}] appId={1} section={2} {3}" -f $exist, $a.AppId, $a.Section, $a.Exe)
    }
    foreach ($leaf in @($byLeaf.Keys)) {
        $group = @($byLeaf[$leaf].ToArray())
        if ($group.Count -gt 1) {
            $paths = @($group | ForEach-Object { $_.Exe } | Select-Object -Unique)
            if ($paths.Count -gt 1) {
                Write-Host ("WARN: IFEO basename '{0}' maps to multiple paths — last Apply wins per name:" -f $group[0].Leaf) -ForegroundColor Yellow
                $paths | ForEach-Object { Write-Host ("         {0}" -f $_) -ForegroundColor Yellow }
            }
        }
    }
}

$existing = @(Get-NextGpuIfeoEntries)
Write-Host ("Current NextGPU IFEO entries: {0}" -f $existing.Count)
foreach ($e in $existing) {
    Write-Host ("  {0} => {1}" -f $e.Name, $e.Debugger)
}

$steamServiceIfeo = Join-Path $PSScriptRoot 'Register-NextGpuSteamServiceIfeo.ps1'
$adminHelperIfeo = Join-Path $PSScriptRoot 'Register-NextGpuAdminHelperIfeo.ps1'
if ($Status) {
    if (Test-Path -LiteralPath $steamServiceIfeo) {
        & $steamServiceIfeo -Status
    }
    if (Test-Path -LiteralPath $adminHelperIfeo) {
        & $adminHelperIfeo -Status
    }
    exit 0
}

if ($Clear) {
    if ($WhatIf) {
        Write-Host ("WhatIf: would clear {0} IFEO key(s)" -f $existing.Count)
        exit 0
    }
    $cleared = 0
    foreach ($e in $existing) {
        $key = "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\$($e.Name)"
        if (Test-Path -LiteralPath $key) {
            Remove-Item -LiteralPath $key -Recurse -Force
            Write-Host "Cleared IFEO: $($e.Name)"
            $cleared++
        }
    }
    Write-Host "OK cleared $cleared NextGPU IFEO key(s)."
    if (Test-Path -LiteralPath $steamServiceIfeo) {
        & $steamServiceIfeo -Clear
    }
    if (Test-Path -LiteralPath $adminHelperIfeo) {
        & $adminHelperIfeo -Clear
    }
    exit 0
}

# Apply
if (-not $launcher) {
    throw 'NextGPU.Launcher.exe not found under Program Files\NextGPU\Launcher. Install Launcher first.'
}
if (-not $resolvedPath) {
    throw 'resolved-appids.txt not found.'
}

$admins = @(Get-AdminGameExesFromResolvedAppIds -Path $resolvedPath)
if ($admins.Count -eq 0) {
    Write-Host 'No non-Steam @ADMIN game EXEs to register (Steam IFEO skipped by design).' -ForegroundColor Yellow
    # Still clear stale NextGPU IFEO (e.g. old Steam game Debuggers).
    if (-not $WhatIf) {
        $cleared = 0
        foreach ($e in @(Get-NextGpuIfeoEntries)) {
            $key = "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\$($e.Name)"
            if (Test-Path -LiteralPath $key) {
                Remove-Item -LiteralPath $key -Recurse -Force
                Write-Host "Cleared stale IFEO: $($e.Name)" -ForegroundColor Yellow
                $cleared++
            }
        }
        Write-Host "OK cleared $cleared stale NextGPU IFEO key(s)."
    }
    exit 0
}

# Unique by leaf — prefer existing path
$unique = [ordered]@{}
foreach ($a in ($admins | Sort-Object { -not $_.Exists }, AppId)) {
    $leafKey = $a.Leaf.ToLowerInvariant()
    if (-not $unique.Contains($leafKey)) {
        $unique[$leafKey] = $a
    }
}

$ok = 0
$fail = 0
foreach ($leafKey in $unique.Keys) {
    $a = $unique[$leafKey]
    if ($WhatIf) {
        Write-Host ("WhatIf: IFEO {0} <- {1}" -f $a.Leaf, $a.Exe)
        $ok++
        continue
    }
    try {
        & $registerScript -GameExe $a.Exe -LauncherExe $launcher
        if ($LASTEXITCODE -ne 0 -and $null -ne $LASTEXITCODE) {
            throw "Register-NextGpuGameIfeo exit $LASTEXITCODE"
        }
        $ok++
    }
    catch {
        Write-Host ("FAIL {0}: {1}" -f $a.Leaf, $_.Exception.Message) -ForegroundColor Red
        $fail++
    }
}

# Drop stale NextGPU IFEO keys that are no longer in the non-Steam @ADMIN set
# (includes former Steam game Debuggers from older Sync runs).
$wantLeaves = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
foreach ($leafKey in $unique.Keys) { [void]$wantLeaves.Add($leafKey) }
$staleCleared = 0
if (-not $WhatIf) {
    foreach ($e in $existing) {
        $leafKey = $e.Name.ToLowerInvariant()
        if ($wantLeaves.Contains($leafKey)) { continue }
        $key = "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\$($e.Name)"
        if (Test-Path -LiteralPath $key) {
            Remove-Item -LiteralPath $key -Recurse -Force
            Write-Host "Cleared stale IFEO (not in non-Steam @ADMIN set): $($e.Name)" -ForegroundColor Yellow
            $staleCleared++
        }
    }
}

Write-Host ("Done. Registered={0} Failed={1} StaleCleared={2}" -f $ok, $fail, $staleCleared)
Write-Host 'Steam: early ensure-game-prereqs (launchGame/Playnite) then normal Play as nextGPU-steam — no Steam IFEO.'
Write-Host 'Non-Steam @ADMIN: IFEO → Launcher → pipe elevate → NextGPU-Admin.'
Write-Host 'Anti-cheat: test each elevated title; clear IFEO for titles that break.'
if ($fail -gt 0) { exit 1 }
exit 0
