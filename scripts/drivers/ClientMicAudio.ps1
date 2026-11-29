#Requires -Version 5.1
<#
.SYNOPSIS
  Shared helpers for Steam Streaming Microphone install/verify and default recording device.
#>

$script:SteamMicCaptureNeedle = 'Steam Streaming Microphone'
$script:SteamMicStatePath = Join-Path $env:ProgramData 'nextGPU\client-mic-default-recording.json'
$script:ClientMicSinkPrefPath = Join-Path $env:ProgramData 'nextGPU\client-mic-sink.json'
$script:VbCableCaptureNeedle = 'CABLE Output'
$script:VbCableRenderNeedle = 'CABLE Input'
$script:SteamAudioInfNames = @(
    'SteamStreamingMicrophone.inf',
    'SteamStreamingSpeakers.inf'
)

function Get-SteamClientInstallRoots {
    <#
      Steam client folder and/or shared driver folder under Common Files\Steam.
      Mic INFs often live only under Common Files\Steam\drivers (no steam.exe there).
    #>
    $roots = New-Object System.Collections.Generic.List[string]
    $seen = @{}

    function Add-SteamRoot([string]$Path) {
        if ([string]::IsNullOrWhiteSpace($Path)) { return }
        try {
            if (-not (Test-Path -LiteralPath $Path -PathType Container)) { return }
            $full = [System.IO.Path]::GetFullPath($Path.TrimEnd('\', '/'))
        }
        catch { return }
        $key = $full.ToLowerInvariant()
        if ($seen.ContainsKey($key)) { return }
        $seen[$key] = $true
        [void]$roots.Add($full)
    }

    if (-not [string]::IsNullOrWhiteSpace($env:NEXTGPU_STEAM_INSTALL_PATH)) {
        Add-SteamRoot $env:NEXTGPU_STEAM_INSTALL_PATH.Trim().Trim('"')
    }

    if (-not (Get-Command Get-SteamInstallPath -ErrorAction SilentlyContinue)) {
        $aclHelper = Join-Path $PSScriptRoot '..\runtime\Steam-LibraryAcl.ps1'
        if (Test-Path -LiteralPath $aclHelper) {
            . $aclHelper
        }
    }
    if (Get-Command Get-SteamInstallPath -ErrorAction SilentlyContinue) {
        Add-SteamRoot (Get-SteamInstallPath)
    }

    foreach ($hive in @(
            'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam',
            'HKLM:\SOFTWARE\Valve\Steam',
            'HKCU:\SOFTWARE\Valve\Steam'
        )) {
        try {
            $p = (Get-ItemProperty -LiteralPath $hive -Name InstallPath -ErrorAction Stop).InstallPath
            if ($p) { Add-SteamRoot $p }
        }
        catch { }
    }

    # Prefer Environment API — ${env:CommonProgramFiles(x86)} can be empty in some hosts.
    $commonX86 = [Environment]::GetEnvironmentVariable('CommonProgramFiles(x86)')
    $common = [Environment]::GetEnvironmentVariable('CommonProgramFiles')
    $pfX86 = [Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    $pf = [Environment]::GetEnvironmentVariable('ProgramFiles')
    foreach ($base in @($commonX86, $common, $pfX86, $pf)) {
        if ($base) { Add-SteamRoot (Join-Path $base 'Steam') }
    }

    # Explicit Common Files\Steam paths (shared Steam audio drivers live here).
    foreach ($base in @($commonX86, $common)) {
        if ($base) {
            Add-SteamRoot (Join-Path $base 'Steam')
            $drivers = Join-Path $base 'Steam\drivers'
            if (Test-Path -LiteralPath $drivers -PathType Container) {
                Add-SteamRoot (Join-Path $base 'Steam')
            }
        }
    }

    try {
        $drives = @(Get-PSDrive -PSProvider FileSystem -ErrorAction SilentlyContinue |
                ForEach-Object { $_.Root.TrimEnd('\') })
    }
    catch {
        $drives = @($env:SystemDrive.TrimEnd('\'))
    }
    if ($drives.Count -eq 0 -and $env:SystemDrive) {
        $drives = @($env:SystemDrive.TrimEnd('\'))
    }

    foreach ($drive in $drives) {
        # steam.exe locations
        foreach ($suffix in @(
                'Steam',
                'Program Files\Steam',
                'Program Files (x86)\Steam',
                'SteamLibrary\Steam',
                'Games\Steam'
            )) {
            $candidate = Join-Path $drive $suffix
            if (Test-Path -LiteralPath (Join-Path $candidate 'steam.exe') -PathType Leaf) {
                Add-SteamRoot $candidate
            }
        }
        # Shared driver folder (no steam.exe) — required for Microphone INF
        foreach ($suffix in @(
                'Program Files (x86)\Common Files\Steam',
                'Program Files\Common Files\Steam',
                'Common Files\Steam'
            )) {
            Add-SteamRoot (Join-Path $drive $suffix)
        }
    }

    return @($roots)
}

function Get-SteamAudioInfArchRank([string]$Path) {
    if ($Path -match '(?i)[\\/]x64[\\/]') { return 0 }
    if ($Path -match '(?i)[\\/]arm64[\\/]') { return 1 }
    if ($Path -match '(?i)[\\/]x86[\\/]') { return 2 }
    return 3
}

function Add-SteamAudioInfCandidate {
    param(
        [System.Collections.Generic.List[string]]$List,
        [hashtable]$Seen,
        [string]$Path
    )
    if ([string]::IsNullOrWhiteSpace($Path)) { return }
    try {
        if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return }
        $full = [System.IO.Path]::GetFullPath($Path)
    }
    catch { return }
    $key = $full.ToLowerInvariant()
    if ($Seen.ContainsKey($key)) { return }
    $Seen[$key] = $true
    [void]$List.Add($full)
}

function Get-SteamAudioInfPaths {
    <#
      Returns SteamStreamingMicrophone.inf and SteamStreamingSpeakers.inf paths.
      Mic endpoint requires SteamStreamingMicrophone.inf (Speakers INF alone is not enough).
      Searches Steam client trees and Common Files\Steam\drivers (recursive under drivers).
    #>
    $subdirs = @('x64', 'x86', 'arm64')
    $found = New-Object System.Collections.Generic.List[string]
    $seen = @{}

    foreach ($root in @(Get-SteamClientInstallRoots)) {
        foreach ($sub in $subdirs) {
            $dirs = @(
                (Join-Path $root "drivers\Windows10\$sub"),
                (Join-Path $root "Steam\drivers\Windows10\$sub"),
                (Join-Path $root "Windows10\$sub")  # root already ...\Steam\drivers
            )
            foreach ($dir in $dirs) {
                if (-not (Test-Path -LiteralPath $dir -PathType Container)) { continue }
                foreach ($name in $script:SteamAudioInfNames) {
                    Add-SteamAudioInfCandidate -List $found -Seen $seen -Path (Join-Path $dir $name)
                }
            }
        }

        # Recursive fallback under drivers\ (catches layout quirks / missing arch folders).
        foreach ($driversRel in @('drivers', 'Steam\drivers', '')) {
            $driversDir = if ($driversRel) { Join-Path $root $driversRel } else { $root }
            if (-not (Test-Path -LiteralPath $driversDir -PathType Container)) { continue }
            # Bound recurse: only if this looks like a Steam drivers tree
            $looksLikeDrivers = ($driversDir -match '(?i)[\\/]drivers$') -or
                (Test-Path -LiteralPath (Join-Path $driversDir 'Windows10') -PathType Container)
            if (-not $looksLikeDrivers) { continue }
            foreach ($name in $script:SteamAudioInfNames) {
                Get-ChildItem -LiteralPath $driversDir -Filter $name -File -Recurse -ErrorAction SilentlyContinue |
                    ForEach-Object { Add-SteamAudioInfCandidate -List $found -Seen $seen -Path $_.FullName }
            }
        }
    }

    # Direct Common Files probes (do not depend on root discovery).
    foreach ($envName in @('CommonProgramFiles(x86)', 'CommonProgramFiles')) {
        $base = [Environment]::GetEnvironmentVariable($envName)
        if (-not $base) { continue }
        foreach ($sub in $subdirs) {
            $dir = Join-Path $base "Steam\drivers\Windows10\$sub"
            foreach ($name in $script:SteamAudioInfNames) {
                Add-SteamAudioInfCandidate -List $found -Seen $seen -Path (Join-Path $dir $name)
            }
        }
        $driversDir = Join-Path $base 'Steam\drivers'
        if (Test-Path -LiteralPath $driversDir -PathType Container) {
            foreach ($name in $script:SteamAudioInfNames) {
                Get-ChildItem -LiteralPath $driversDir -Filter $name -File -Recurse -ErrorAction SilentlyContinue |
                    ForEach-Object { Add-SteamAudioInfCandidate -List $found -Seen $seen -Path $_.FullName }
            }
        }
    }

    # One path per INF basename; prefer x64 > arm64 > x86.
    $byName = @{}
    foreach ($path in $found) {
        $baseName = [System.IO.Path]::GetFileName($path).ToLowerInvariant()
        if (-not $byName.ContainsKey($baseName)) {
            $byName[$baseName] = $path
            continue
        }
        $prev = $byName[$baseName]
        if ((Get-SteamAudioInfArchRank $path) -lt (Get-SteamAudioInfArchRank $prev)) {
            $byName[$baseName] = $path
        }
    }

    $selected = @($byName.Values)
    # Mic first so capture is installed before/with speakers.
    return @(
        $selected |
            Sort-Object {
                if ($_ -match '(?i)SteamStreamingMicrophone\.inf$') { 0 } else { 1 }
            }, { Get-SteamAudioInfArchRank $_ }, { $_ }
    )
}

function Get-SteamAudioInfPath {
    # Prefer microphone INF; fall back to speakers for legacy callers.
    $all = @(Get-SteamAudioInfPaths)
    if ($all.Count -eq 0) { return $null }
    $mic = $all | Where-Object { $_ -match 'SteamStreamingMicrophone\.inf$' } | Select-Object -First 1
    if ($mic) { return $mic }
    return $all[0]
}

function Get-AudioDeviceStateName([int]$State) {
    $parts = New-Object System.Collections.Generic.List[string]
    if ($State -band 1) { [void]$parts.Add('ACTIVE') }
    if ($State -band 2) { [void]$parts.Add('DISABLED') }
    if ($State -band 4) { [void]$parts.Add('NOTPRESENT') }
    if ($State -band 8) { [void]$parts.Add('UNPLUGGED') }
    if ($parts.Count -eq 0) { return "UNKNOWN($State)" }
    return ($parts -join '+')
}

function Test-IsRemoteDesktopSession {
    try {
        $name = [string]$env:SESSIONNAME
        if ($name -like 'RDP-*') { return $true }
    } catch { }
    try {
        Add-Type -MemberDefinition @'
[DllImport("user32.dll")] public static extern int GetSystemMetrics(int nIndex);
'@ -Name 'Sm' -Namespace 'NextGpuNative' -ErrorAction SilentlyContinue
        # SM_REMOTESESSION = 0x1000
        if ([NextGpuNative.Sm]::GetSystemMetrics(0x1000) -ne 0) { return $true }
    } catch { }
    return $false
}

function Test-SteamVacNameMatch {
    param([string]$FriendlyName, [string]$DeviceDesc, [string]$InterfaceName)
    $blob = @($FriendlyName, $DeviceDesc, $InterfaceName) -join ' '
    return ($blob -like '*Steam Streaming Microphone*')
}

function Get-AudioDeviceList {
    param(
        [ValidateSet('Capture', 'Render')][string]$Flow,
        [switch]$AllStates
    )

    # Parse MMDevices registry for friendly names + DeviceState.
    # Under RDP / some Win11 builds FriendlyName is only "Microphone"/"Speakers" while
    # DeviceDesc (pkey 2) is "Steam Streaming Microphone" — match BOTH.
    $flowKey = if ($Flow -eq 'Capture') { 'Capture' } else { 'Render' }
    $root = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\$flowKey"
    $list = @()
    if (Test-Path -LiteralPath $root) {
        Get-ChildItem -LiteralPath $root -ErrorAction SilentlyContinue | ForEach-Object {
            $propsPath = Join-Path $_.PsPath 'Properties'
            if (-not (Test-Path -LiteralPath $propsPath)) { return }
            $friendly = $null
            $deviceDesc = $null
            $iface = $null
            try {
                $p = Get-ItemProperty -LiteralPath $propsPath -ErrorAction SilentlyContinue
                $friendly = [string]$p.'{a45c254e-df1c-4efd-8020-67d146a850e0},14'
                $deviceDesc = [string]$p.'{a45c254e-df1c-4efd-8020-67d146a850e0},2'
                $iface = [string]$p.'{b3f8fa53-0004-438e-9003-51a46e139bfc},6'
            } catch { }
            $state = 0
            try { $state = [int](Get-ItemProperty -LiteralPath $_.PsPath -Name 'DeviceState' -ErrorAction SilentlyContinue).DeviceState } catch { }
            # Active-only unless AllStates (bit0 = ACTIVE; other bits may combine)
            if (-not $AllStates -and (($state -band 1) -eq 0)) { return }
            $guid = $_.PSChildName
            $display = if ($friendly) { $friendly } elseif ($deviceDesc) { $deviceDesc } else { $guid }
            $list += [pscustomobject]@{
                Id          = $guid
                Name        = $display
                FriendlyName = $friendly
                DeviceDesc  = $deviceDesc
                InterfaceName = $iface
                Flow        = $Flow
                State       = $state
                StateName   = Get-AudioDeviceStateName $state
                IsSteamVac  = [bool](Test-SteamVacNameMatch -FriendlyName $friendly -DeviceDesc $deviceDesc -InterfaceName $iface)
            }
        }
    }
    return $list
}

function Test-SteamVacEndpointUsable {
    <#
      ACTIVE is ideal. Under RDP the endpoint often shows UNPLUGGED/NOTPRESENT in this
      session while Console apps still use it — treat non-DISABLED MMDevices as usable.
    #>
    param($Endpoint)
    if (-not $Endpoint) { return $false }
    $state = [int]$Endpoint.State
    if (($state -band 2) -ne 0) { return $false } # DISABLED
    if (($state -band 1) -ne 0) { return $true }  # ACTIVE
    if (Test-IsRemoteDesktopSession) { return $true }
    return $false
}

function Find-SteamStreamingMicDevices {
    param([switch]$AllStates)
    $capture = @(Get-AudioDeviceList -Flow Capture -AllStates:$AllStates | Where-Object { $_.IsSteamVac })
    $render = @(Get-AudioDeviceList -Flow Render -AllStates:$AllStates | Where-Object {
            $_.IsSteamVac -and ($_.Name -notlike '*Steam Streaming Speakers*') -and ($_.DeviceDesc -notlike '*Steam Streaming Speakers*')
        })
    # Game sink "Steam Streaming Speakers" must never be treated as mic render.
    $render = @($render | Where-Object {
            $blob = @($_.FriendlyName, $_.DeviceDesc, $_.InterfaceName) -join ' '
            $blob -notlike '*Steam Streaming Speakers*'
        })
    $activeCap = @($capture | Where-Object { Test-SteamVacEndpointUsable $_ })
    $activeRen = @($render | Where-Object { Test-SteamVacEndpointUsable $_ })
    [pscustomobject]@{
        Capture       = $(if ($AllStates) { $capture } else { $activeCap })
        Render        = $(if ($AllStates) { $render } else { $activeRen })
        HasCapture    = ($activeCap.Count -gt 0)
        HasRender     = ($activeRen.Count -gt 0)
        CaptureAll    = $capture
        RenderAll     = $render
        HasCaptureAny = ($capture.Count -gt 0)
        HasRenderAny  = ($render.Count -gt 0)
        RemoteSession = [bool](Test-IsRemoteDesktopSession)
    }
}

function Find-VbCableDevices {
    param([switch]$AllStates)
    $cap = @(Get-AudioDeviceList -Flow Capture -AllStates:$AllStates | Where-Object {
            $_.Name -like '*CABLE Output*' -or $_.Name -like '*VB-Audio Virtual Cable*'
        })
    $ren = @(Get-AudioDeviceList -Flow Render -AllStates:$AllStates | Where-Object {
            $_.Name -like '*CABLE Input*' -or $_.Name -like '*VB-Audio Virtual Cable*'
        })
    $activeCap = @($cap | Where-Object { ($_.State -band 1) -ne 0 })
    $activeRen = @($ren | Where-Object { ($_.State -band 1) -ne 0 })
    [pscustomobject]@{
        Capture    = $activeCap
        Render     = $activeRen
        HasCapture = ($activeCap.Count -gt 0)
        HasRender  = ($activeRen.Count -gt 0)
        Ready      = (($activeCap.Count -gt 0) -and ($activeRen.Count -gt 0))
    }
}

function Save-ClientMicSinkPreference {
    param(
        [ValidateSet('steam-mic', 'vb-cable')][string]$Sink,
        [string]$Detail = ''
    )
    $dir = Split-Path -Parent $script:ClientMicSinkPrefPath
    if (-not (Test-Path -LiteralPath $dir)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
    [pscustomobject]@{
        SavedAt = (Get-Date).ToString('o')
        Sink    = $Sink
        Detail  = $Detail
    } | ConvertTo-Json | Set-Content -LiteralPath $script:ClientMicSinkPrefPath -Encoding UTF8
}

function Get-ClientMicSinkPreference {
    if (-not (Test-Path -LiteralPath $script:ClientMicSinkPrefPath)) {
        return [pscustomobject]@{ Sink = 'steam-mic'; Detail = '' }
    }
    try {
        return Get-Content -LiteralPath $script:ClientMicSinkPrefPath -Raw | ConvertFrom-Json
    } catch {
        return [pscustomobject]@{ Sink = 'steam-mic'; Detail = '' }
    }
}

function Test-SteamMicKsWithoutMm {
    <#
      True when Valve KS interfaces exist but AudioEndpointBuilder never created MMDevices.
      Common on some Win11 24H2 builds — WASAPI cannot open Steam Streaming Microphone.
    #>
    $ks = @(Get-SteamKsDeviceInterfaces)
    $mm = Find-SteamStreamingMicDevices -AllStates
    return [pscustomobject]@{
        KsCount     = $ks.Count
        HasKs       = ($ks.Count -gt 0)
        HasMmCapture = [bool]$mm.HasCapture
        HasMmRender  = [bool]$mm.HasRender
        Broken      = (($ks.Count -gt 0) -and (-not $mm.HasCapture))
    }
}

function Get-SteamMicPnpDevices {
    $out = @()
    try {
        $out = @(Get-PnpDevice -ErrorAction SilentlyContinue |
                Where-Object {
                    $_.InstanceId -like 'ROOT\SteamStreamingMicrophone*' -or
                    $_.InstanceId -like 'ROOT\SteamStreamingSpeakers*' -or
                    ($_.FriendlyName -and (
                        $_.FriendlyName -like '*Steam Streaming Microphone*' -or
                        $_.FriendlyName -like '*Steam Streaming Speakers*'
                    ))
                } |
                Select-Object Status, Class, FriendlyName, InstanceId, Problem)
    } catch { }
    return $out
}

function Get-SteamAudioDriverServiceNames {
    return @('SteamStreamingMicrophone', 'SteamStreamingSpeakers')
}

function Get-SteamAudioDriverServiceStatus {
    $list = @()
    foreach ($name in Get-SteamAudioDriverServiceNames) {
        $svc = Get-Service -Name $name -ErrorAction SilentlyContinue
        $driverPath = Join-Path $env:SystemRoot "System32\drivers\$name.sys"
        $sc = $null
        try {
            $sc = (& sc.exe query $name 2>&1 | Out-String).Trim()
        } catch { }
        $list += [pscustomobject]@{
            Name       = $name
            Present    = [bool]$svc
            Status     = if ($svc) { [string]$svc.Status } else { 'Missing' }
            StartType  = if ($svc) { [string]$svc.StartType } else { 'n/a' }
            SysExists  = (Test-Path -LiteralPath $driverPath -PathType Leaf)
            SysPath    = $driverPath
            ScQuery    = $sc
        }
    }
    return $list
}

function Start-SteamAudioDriverServices {
    $messages = New-Object System.Collections.Generic.List[string]
    foreach ($name in Get-SteamAudioDriverServiceNames) {
        $sys = Join-Path $env:SystemRoot "System32\drivers\$name.sys"
        if (-not (Test-Path -LiteralPath $sys -PathType Leaf)) {
            [void]$messages.Add("driver file missing: $sys")
            continue
        }
        # Kernel drivers: prefer sc.exe start (StartType=3 demand-start in INF).
        $out = & sc.exe start $name 2>&1 | Out-String
        $code = $LASTEXITCODE
        # 0 = started, 1056 = already running
        if ($code -eq 0 -or $code -eq 1056 -or ($out -match '(?i)RUNNING|already')) {
            [void]$messages.Add("sc start $name OK (exit=$code) $($out.Trim())")
        } else {
            [void]$messages.Add("sc start $name FAILED (exit=$code) $($out.Trim())")
            try {
                Start-Service -Name $name -ErrorAction Stop
                [void]$messages.Add("Start-Service $name OK")
            } catch {
                [void]$messages.Add("Start-Service ${name}: $($_.Exception.Message)")
            }
        }
    }
    return @($messages)
}

function Restart-WindowsAudioStack {
    $messages = New-Object System.Collections.Generic.List[string]
    foreach ($name in @('AudioEndpointBuilder', 'Audiosrv')) {
        try {
            $svc = Get-Service -Name $name -ErrorAction Stop
            if ($svc.Status -ne 'Running') {
                Start-Service -Name $name -ErrorAction Stop
                [void]$messages.Add("Start-Service $name (was $($svc.Status))")
            } else {
                Restart-Service -Name $name -Force -ErrorAction Stop
                [void]$messages.Add("Restart-Service $name OK")
            }
        } catch {
            [void]$messages.Add("Audio service ${name}: $($_.Exception.Message)")
        }
    }
    Start-Sleep -Seconds 2
    return @($messages)
}

function Get-SteamKsDeviceInterfaces {
    # KSCATEGORY_CAPTURE / RENDER / AUDIO — endpoints only appear after these exist.
    $guids = @(
        '{65e8773d-8f56-11d0-a3b9-00a0c9223196}', # CAPTURE
        '{65e8773e-8f56-11d0-a3b9-00a0c9223196}', # RENDER
        '{6994ad04-93ef-11d0-a3cc-00a0c9223196}'  # AUDIO
    )
    $hits = @()
    foreach ($g in $guids) {
        $root = "HKLM:\SYSTEM\CurrentControlSet\Control\DeviceClasses\$g"
        if (-not (Test-Path -LiteralPath $root)) { continue }
        foreach ($child in @(Get-ChildItem -LiteralPath $root -ErrorAction SilentlyContinue)) {
            $name = [string]$child.PSChildName
            if ($name -notmatch '(?i)STEAMSTREAMING') { continue }
            $hits += [pscustomobject]@{
                Category = $g
                Key      = $name
            }
        }
    }
    return $hits
}

function Start-SteamClientForMicEndpoints {
    <#
      Some hosts only materialize Steam VAC MM endpoints after steam.exe has run once.
    #>
    $messages = New-Object System.Collections.Generic.List[string]
    $steamExe = $null
    foreach ($root in @(Get-SteamClientInstallRoots)) {
        $cand = Join-Path $root 'steam.exe'
        if (Test-Path -LiteralPath $cand -PathType Leaf) {
            $steamExe = $cand
            break
        }
    }
    if (-not $steamExe) {
        [void]$messages.Add('steam.exe not found — skip Steam client kick')
        return @($messages)
    }

    $running = Get-Process -Name 'steam' -ErrorAction SilentlyContinue
    if ($running) {
        [void]$messages.Add("steam.exe already running (pid=$($running.Id -join ','))")
        return @($messages)
    }

    try {
        Start-Process -FilePath $steamExe -ArgumentList '-silent' -WindowStyle Minimized -ErrorAction Stop
        [void]$messages.Add("Started steam.exe -silent: $steamExe")
        Start-Sleep -Seconds 12
    } catch {
        [void]$messages.Add("Start steam.exe failed: $($_.Exception.Message)")
    }
    return @($messages)
}

function Repair-SteamStreamingMicForceReinstall {
    <#
      Clean remove ROOT devices + published oem packages, reinstall x64 INFs only,
      then start services / Steam / audio stack. Use when PnP OK but no MM endpoints.
    #>
    $messages = New-Object System.Collections.Generic.List[string]
    $pnputil = Join-Path $env:SystemRoot 'System32\pnputil.exe'

    foreach ($d in @(Get-SteamMicPnpDevices)) {
        try {
            $out = & $pnputil /remove-device "$($d.InstanceId)" 2>&1 | Out-String
            [void]$messages.Add("pnputil /remove-device $($d.InstanceId) exit=$LASTEXITCODE $($out.Trim())")
        } catch {
            [void]$messages.Add("remove-device $($d.InstanceId): $($_.Exception.Message)")
        }
        try {
            Disable-PnpDevice -InstanceId $d.InstanceId -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
            Remove-PnpDevice -InstanceId $d.InstanceId -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
        } catch { }
    }

    # Delete published packages whose Original Name mentions SteamStreamingMicrophone/Speakers
    try {
        $enum = & $pnputil /enum-drivers 2>&1 | Out-String
        $blocks = $enum -split '(?=Published Name:)'
        foreach ($block in $blocks) {
            if ($block -notmatch '(?i)SteamStreaming(Microphone|Speakers)') { continue }
            if ($block -match 'Published Name:\s+(\S+)') {
                $pub = $Matches[1]
                $out = & $pnputil /delete-driver $pub /uninstall /force 2>&1 | Out-String
                [void]$messages.Add("pnputil /delete-driver $pub exit=$LASTEXITCODE $($out.Trim())")
            }
        }
    } catch {
        [void]$messages.Add("enum/delete drivers: $($_.Exception.Message)")
    }

    Start-Sleep -Seconds 2
    $inst = Install-SteamAudioDriversInf
    [void]$messages.Add("reinstall: $($inst.Message)")
    if (-not $inst.Ok) {
        return [pscustomobject]@{ Ok = $false; Messages = @($messages) }
    }

    foreach ($m in @(Start-SteamAudioDriverServices)) { [void]$messages.Add($m) }
    foreach ($m in @(Start-SteamClientForMicEndpoints)) { [void]$messages.Add($m) }
    foreach ($m in @(Restart-WindowsAudioStack)) { [void]$messages.Add($m) }
    try { $null = & $pnputil /scan-devices 2>&1 } catch { }
    Start-Sleep -Seconds 5

    $devs = Find-SteamStreamingMicDevices -AllStates
    return [pscustomobject]@{
        Ok       = [bool]$devs.HasCapture
        Messages = @($messages)
        Devices  = $devs
    }
}

function Enable-SteamStreamingMicHardware {
    <#
      PnP OK is not enough: SteamStreamingMicrophone.sys is demand-start and MM endpoints
      only appear after the kernel service runs and AudioEndpointBuilder re-enumerates KS.
      On some Win11 hosts, Steam.exe must also have run once.
    #>
    $messages = New-Object System.Collections.Generic.List[string]
    $pnputil = Join-Path $env:SystemRoot 'System32\pnputil.exe'

    foreach ($m in @(Start-SteamAudioDriverServices)) { [void]$messages.Add($m) }

    # Disable/Enable cycle forces KS re-register (pnputil /enable-device often unsupported).
    try {
        $devs = @(Get-PnpDevice -ErrorAction SilentlyContinue |
                Where-Object {
                    $_.InstanceId -like 'ROOT\SteamStreamingMicrophone*' -or
                    $_.InstanceId -like 'ROOT\SteamStreamingSpeakers*'
                })
        foreach ($d in $devs) {
            try {
                Disable-PnpDevice -InstanceId $d.InstanceId -Confirm:$false -ErrorAction Stop
                [void]$messages.Add("Disable-PnpDevice $($d.InstanceId) OK")
            } catch {
                [void]$messages.Add("Disable-PnpDevice $($d.InstanceId): $($_.Exception.Message)")
            }
        }
        Start-Sleep -Seconds 2
        foreach ($d in $devs) {
            try {
                Enable-PnpDevice -InstanceId $d.InstanceId -Confirm:$false -ErrorAction Stop
                [void]$messages.Add("Enable-PnpDevice $($d.InstanceId) OK")
            } catch {
                [void]$messages.Add("Enable-PnpDevice $($d.InstanceId): $($_.Exception.Message)")
            }
        }
    } catch {
        [void]$messages.Add("PnP disable/enable cycle: $($_.Exception.Message)")
    }

    foreach ($m in @(Start-SteamAudioDriverServices)) { [void]$messages.Add("retry: $m") }
    foreach ($m in @(Start-SteamClientForMicEndpoints)) { [void]$messages.Add($m) }
    foreach ($m in @(Restart-WindowsAudioStack)) { [void]$messages.Add($m) }

    # If MM endpoints exist but DISABLED/UNPLUGGED (common under RDP), force ACTIVE.
    foreach ($flow in @('Capture', 'Render')) {
        $eps = @(Get-AudioDeviceList -Flow $flow -AllStates | Where-Object { $_.IsSteamVac })
        foreach ($ep in $eps) {
            if ($ep.DeviceDesc -like '*Steam Streaming Speakers*' -or $ep.Name -like '*Steam Streaming Speakers*') {
                continue
            }
            $state = [int]$ep.State
            # Clear DISABLED + UNPLUGGED + NOTPRESENT; set ACTIVE.
            $newState = 1
            if ($newState -ne $state) {
                $key = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\$flow\$($ep.Id)"
                try {
                    Set-ItemProperty -LiteralPath $key -Name 'DeviceState' -Value $newState -Type DWord -Force
                    [void]$messages.Add("MMDevices $flow '$($ep.Name)' DeviceState $state -> $newState")
                } catch {
                    [void]$messages.Add("MMDevices $flow '$($ep.Name)' DeviceState set failed: $($_.Exception.Message)")
                }
            } else {
                [void]$messages.Add("MMDevices $flow '$($ep.Name)' DeviceState=$state ($(Get-AudioDeviceStateName $state))")
            }
        }
    }

    try {
        $null = & $pnputil /scan-devices 2>&1
        [void]$messages.Add('pnputil /scan-devices done')
    } catch {
        [void]$messages.Add("pnputil /scan-devices: $($_.Exception.Message)")
    }

    return [pscustomobject]@{
        Messages = @($messages)
    }
}

function Write-SteamMicDiagnostics {
    param(
        [string]$Prefix = '  [diag]'
    )
    function D([string]$m) { Write-Host "$Prefix $m" -ForegroundColor DarkYellow }

    try {
        $os = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue
        if ($os) {
            D ("OS={0} Caption={1} ProductType={2} (1=Workstation 2=DC 3=Server)" -f $os.Version, $os.Caption, $os.ProductType)
        }
    } catch { }

    D '--- Driver services (demand-start kernel) ---'
    foreach ($s in @(Get-SteamAudioDriverServiceStatus)) {
        D ("Service {0}: Present={1} Status={2} StartType={3} SysExists={4}" -f $s.Name, $s.Present, $s.Status, $s.StartType, $s.SysExists)
        if ($s.ScQuery) {
            foreach ($line in ($s.ScQuery -split "`r?`n" | Where-Object { $_ -match 'STATE|SERVICE_NAME|WIN32_EXIT|REASON' })) {
                D ("  sc: $line")
            }
        }
    }

    D '--- Audio user-mode services ---'
    foreach ($name in @('Audiosrv', 'AudioEndpointBuilder', 'AudioSrv')) {
        $svc = Get-Service -Name $name -ErrorAction SilentlyContinue
        if ($svc) {
            D ("Service {0}: {1} ({2})" -f $name, $svc.Status, $svc.StartType)
        }
    }

    D '--- PnP devices (Steam streaming audio) ---'
    $pnp = @(Get-SteamMicPnpDevices)
    if ($pnp.Count -eq 0) {
        D 'No ROOT\SteamStreamingMicrophone / Speakers PnP devices found.'
    } else {
        foreach ($d in $pnp) {
            D ("PnP Status={0} Class={1} Name={2} Id={3} Problem={4}" -f $d.Status, $d.Class, $d.FriendlyName, $d.InstanceId, $d.Problem)
        }
    }

    D '--- MMDevices Capture (all states, Steam needle or Steam in name) ---'
    $capAll = @(Get-AudioDeviceList -Flow Capture -AllStates)
    $capSteam = @($capAll | Where-Object { $_.Name -like '*Steam*' })
    if ($capSteam.Count -eq 0) {
        D "No Capture endpoints with 'Steam' in name. Total Capture endpoints: $($capAll.Count)"
        foreach ($d in ($capAll | Select-Object -First 8)) {
            D ("  other Capture: [{0}] {1}" -f $d.StateName, $d.Name)
        }
        D 'Hint: PnP+service OK but no MM endpoint → KS filter not bound to AudioEndpointBuilder, or Steam client never activated the VAC.'
    } else {
        foreach ($d in $capSteam) {
            D ("Capture [{0}] {1} id={2}" -f $d.StateName, $d.Name, $d.Id)
        }
    }

    D '--- MMDevices Render (Steam needle) ---'
    $renSteam = @(Get-AudioDeviceList -Flow Render -AllStates | Where-Object { $_.Name -like '*Steam*' })
    if ($renSteam.Count -eq 0) {
        D "No Render endpoints with 'Steam' in name."
    } else {
        foreach ($d in $renSteam) {
            D ("Render [{0}] {1} id={2}" -f $d.StateName, $d.Name, $d.Id)
        }
    }

    D '--- KS DeviceClasses (STEAMSTREAMING*) ---'
    $ks = @(Get-SteamKsDeviceInterfaces)
    if ($ks.Count -eq 0) {
        D 'No KS DeviceClasses entries for STEAMSTREAMING — wave filter interfaces were never registered.'
    } else {
        foreach ($k in ($ks | Select-Object -First 12)) {
            D ("KS cat={0} key={1}" -f $k.Category, $k.Key)
        }
        D ("KS interface count: $($ks.Count)")
    }

    D '--- PnP AudioEndpoint class (Steam) ---'
    try {
        $eps = @(Get-PnpDevice -Class AudioEndpoint -ErrorAction SilentlyContinue |
                Where-Object { $_.FriendlyName -like '*Steam*' })
        if ($eps.Count -eq 0) {
            D 'No AudioEndpoint class devices with Steam in name.'
        } else {
            foreach ($e in $eps) {
                D ("AudioEndpoint [{0}] {1} :: {2}" -f $e.Status, $e.FriendlyName, $e.InstanceId)
            }
        }
    } catch {
        D "AudioEndpoint query: $($_.Exception.Message)"
    }

    D '--- INF paths discovered ---'
    foreach ($inf in @(Get-SteamAudioInfPaths)) {
        D "INF $inf"
    }
}

function Install-SteamAudioDriversInf {
    $infs = @(Get-SteamAudioInfPaths)
    $hasMicInf = [bool]($infs | Where-Object { $_ -match '(?i)SteamStreamingMicrophone\.inf$' })
    if ($infs.Count -eq 0 -or -not $hasMicInf) {
        $roots = @(Get-SteamClientInstallRoots)
        $hint = if ($roots.Count -gt 0) { "searched roots: $($roots -join '; ')" } else { 'no Steam roots found' }
        $found = if ($infs.Count -gt 0) { "found only: $($infs -join '; ')" } else { 'found no Steam audio INFs' }
        return [pscustomobject]@{
            Ok        = $false
            Message   = "SteamStreamingMicrophone.inf required but missing ($found; $hint). Check Common Files\Steam\drivers\Windows10\<arch>\ or set NEXTGPU_STEAM_INSTALL_PATH."
            Inf       = if ($infs.Count -gt 0) { $infs[0] } else { $null }
            Infs      = $infs
            HasMicInf = $false
        }
    }

    $messages = New-Object System.Collections.Generic.List[string]
    $anyOk = $false
    $micOk = $false
    $pnputil = Join-Path $env:SystemRoot 'System32\pnputil.exe'

    foreach ($inf in $infs) {
        $isMic = ($inf -match '(?i)SteamStreamingMicrophone\.inf$')
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $pnputil
        $psi.Arguments = "/add-driver `"$inf`" /install"
        $psi.UseShellExecute = $false
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        $p = [System.Diagnostics.Process]::Start($psi)
        $stdout = $p.StandardOutput.ReadToEnd()
        $stderr = $p.StandardError.ReadToEnd()
        $p.WaitForExit()
        $ok = ($p.ExitCode -eq 0 -or $p.ExitCode -eq 259 -or $p.ExitCode -eq 3010)
        if ($ok) {
            $anyOk = $true
            if ($isMic) { $micOk = $true }
        }
        [void]$messages.Add("pnputil exit=$($p.ExitCode) inf=$inf; $stdout $stderr".Trim())
    }

    Start-Sleep -Seconds 3

    $msg = ($messages -join ' | ')
    if (-not $micOk) {
        $msg = "$msg | FAIL: SteamStreamingMicrophone.inf pnputil did not succeed (Speakers-only is not enough)."
    }

    return [pscustomobject]@{
        Ok        = ($anyOk -and $micOk)
        Message   = $msg
        Inf       = $infs[0]
        Infs      = $infs
        HasMicInf = $hasMicInf
    }
}

function Set-DefaultRecordingDeviceByName {
    param([Parameter(Mandatory)][string]$NameNeedle)
    $allCap = @(Get-AudioDeviceList -Flow Capture -AllStates)
    $capture = if ($NameNeedle -like '*Steam Streaming Microphone*') {
        @($allCap | Where-Object { $_.IsSteamVac -and (Test-SteamVacEndpointUsable $_) } | Select-Object -First 1)
    } else {
        @($allCap | Where-Object { $_.Name -like "*$NameNeedle*" -or $_.DeviceDesc -like "*$NameNeedle*" } | Select-Object -First 1)
    }
    if (-not $capture) {
        # Last chance: any Steam VAC capture including UNPLUGGED under RDP.
        if ($NameNeedle -like '*Steam Streaming Microphone*') {
            $capture = @($allCap | Where-Object { $_.IsSteamVac } | Select-Object -First 1)
        }
    }
    if (-not $capture) {
        return [pscustomobject]@{ Ok = $false; Message = "No capture device matching '$NameNeedle'" }
    }
    # Ensure ACTIVE before SetDefault (RDP often leaves UNPLUGGED).
    if (($capture.State -band 1) -eq 0 -or ($capture.State -band 2) -ne 0) {
        $key = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\$($capture.Id)"
        try { Set-ItemProperty -LiteralPath $key -Name 'DeviceState' -Value 1 -Type DWord -Force } catch { }
    }
    # Use AudioSes / PolicyConfig via PowerShell community pattern: nircmd or SoundVolumeView not assumed.
    # Persist selection via registry DeviceState + Role — use IPolicyConfig COM if registered.
    try {
        Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
namespace NextGpuAudio {
  [Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IPolicyConfig {
    int unused1(); int unused2(); int unused3(); int unused4(); int unused5(); int unused6(); int unused7(); int unused8(); int unused9(); int unused10();
    [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
  }
  [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
  class CPolicyConfigClient { }
  public static class Policy {
    public static void SetDefault(string id) {
      var p = (IPolicyConfig)new CPolicyConfigClient();
      p.SetDefaultEndpoint(id, 0);
      p.SetDefaultEndpoint(id, 1);
      p.SetDefaultEndpoint(id, 2);
    }
  }
}
"@ -ErrorAction Stop
        $endpointId = $capture.Id
        if (-not $endpointId) {
            return [pscustomobject]@{ Ok = $false; Message = "Could not resolve endpoint id for '$NameNeedle'" }
        }
        [NextGpuAudio.Policy]::SetDefault($endpointId)
        return [pscustomobject]@{ Ok = $true; Message = "Default recording set to $endpointId ($($capture.Name))"; EndpointId = $endpointId }
    }
    catch {
        return [pscustomobject]@{ Ok = $false; Message = "SetDefaultRecording failed: $($_.Exception.Message)" }
    }
}

function Save-DefaultRecordingState {
    param([string]$PreviousEndpointId)
    $dir = Split-Path -Parent $script:SteamMicStatePath
    if (-not (Test-Path -LiteralPath $dir)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
    $obj = [pscustomobject]@{
        SavedAt            = (Get-Date).ToString('o')
        PreviousEndpointId = $PreviousEndpointId
    }
    $obj | ConvertTo-Json | Set-Content -LiteralPath $script:SteamMicStatePath -Encoding UTF8
}

function Get-CurrentDefaultCaptureEndpointId {
    $comId = $null
    try {
        $enum = New-Object -ComObject MMDeviceEnumerator
        $dev = $enum.GetDefaultAudioEndpoint(1, 0) # eCapture, eConsole
        $comId = $dev.GetId()
    } catch { }

    if ($comId) {
        $allCap = @(Get-AudioDeviceList -Flow Capture -AllStates)
        $match = $allCap | Where-Object {
            $_.Id -eq $comId -or $comId -like "*$($_.Id)*" -or $_.Id -like "*$comId*"
        } | Select-Object -First 1
        # Under RDP, COM often returns the redirected session mic — prefer Steam VAC when present.
        if ($match -and $match.IsSteamVac) { return $comId }
        if (-not (Test-IsRemoteDesktopSession)) { return $comId }
    }

    $steam = Find-SteamStreamingMicDevices -AllStates
    $ep = @($steam.CaptureAll | Where-Object { Test-SteamVacEndpointUsable $_ } | Select-Object -First 1)
    if (-not $ep) { $ep = @($steam.CaptureAll | Select-Object -First 1) }
    if ($ep) { return $ep.Id }
    return $comId
}

function Restore-DefaultRecordingState {
    if (-not (Test-Path -LiteralPath $script:SteamMicStatePath)) {
        return [pscustomobject]@{ Ok = $true; Message = 'No saved recording default to restore' }
    }
    try {
        $state = Get-Content -LiteralPath $script:SteamMicStatePath -Raw | ConvertFrom-Json
        $prev = [string]$state.PreviousEndpointId
        if ([string]::IsNullOrWhiteSpace($prev)) {
            Remove-Item -LiteralPath $script:SteamMicStatePath -Force -ErrorAction SilentlyContinue
            return [pscustomobject]@{ Ok = $true; Message = 'Empty previous id; cleared state' }
        }
        Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
namespace NextGpuAudioRestore {
  [Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IPolicyConfig {
    int unused1(); int unused2(); int unused3(); int unused4(); int unused5(); int unused6(); int unused7(); int unused8(); int unused9(); int unused10();
    [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
  }
  [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
  class CPolicyConfigClient { }
  public static class Policy {
    public static void SetDefault(string id) {
      var p = (IPolicyConfig)new CPolicyConfigClient();
      p.SetDefaultEndpoint(id, 0);
      p.SetDefaultEndpoint(id, 1);
      p.SetDefaultEndpoint(id, 2);
    }
  }
}
"@ -ErrorAction SilentlyContinue
        [NextGpuAudioRestore.Policy]::SetDefault($prev)
        Remove-Item -LiteralPath $script:SteamMicStatePath -Force -ErrorAction SilentlyContinue
        return [pscustomobject]@{ Ok = $true; Message = "Restored default recording to $prev" }
    }
    catch {
        return [pscustomobject]@{ Ok = $false; Message = $_.Exception.Message }
    }
}

function Set-SteamVacSharedAudioFormat {
    <#
      Set Steam Streaming Microphone VAC only (capture + Speakers (Steam Streaming Microphone)
      render) to shared-mode Studio Quality: 2 ch / 32-bit float / 48000 Hz.
      Does NOT touch VB-Cable or Steam Streaming Speakers (game sink).
    #>
    param(
        [int]$SampleRate = 48000,
        [int]$Channels = 2,
        [int]$BitsPerSample = 32
    )

    $messages = New-Object System.Collections.Generic.List[string]
    try {
        Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
namespace NextGpuVacFormat {
  [StructLayout(LayoutKind.Sequential, Pack = 1)]
  public struct WAVEFORMATEX {
    public ushort wFormatTag;
    public ushort nChannels;
    public uint nSamplesPerSec;
    public uint nAvgBytesPerSec;
    public ushort nBlockAlign;
    public ushort wBitsPerSample;
    public ushort cbSize;
  }
  [StructLayout(LayoutKind.Sequential, Pack = 1)]
  public struct WAVEFORMATEXTENSIBLE {
    public WAVEFORMATEX Format;
    public ushort wValidBitsPerSample;
    public uint dwChannelMask;
    public Guid SubFormat;
  }
  [Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IPolicyConfig {
    [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, out IntPtr ppFormat);
    [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool bDefault, out IntPtr ppFormat);
    [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
    [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr pEndpointFormat, IntPtr pMixFormat);
    [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool bDefault, out long hnsDefault, out long hnsMin);
    [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceId, ref long hns);
    [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr pMode);
    [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr pMode);
    [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceId, ref PROPERTYKEY key, IntPtr pv);
    [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceId, ref PROPERTYKEY key, IntPtr pv);
    [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
    [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool visible);
  }
  [StructLayout(LayoutKind.Sequential)]
  public struct PROPERTYKEY { public Guid fmtid; public uint pid; }
  [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
  class CPolicyConfigClient { }
  public static class Format {
    // KSDATAFORMAT_SUBTYPE_IEEE_FLOAT
    static readonly Guid IeeeFloat = new Guid("00000003-0000-0010-8000-00aa00389b71");
    public static int SetStereoFloat48k(string deviceId, uint rate, ushort ch, ushort bits) {
      var wfx = new WAVEFORMATEXTENSIBLE();
      wfx.Format.wFormatTag = 0xFFFE; // WAVE_FORMAT_EXTENSIBLE
      wfx.Format.nChannels = ch;
      wfx.Format.nSamplesPerSec = rate;
      wfx.Format.wBitsPerSample = bits;
      wfx.Format.nBlockAlign = (ushort)(ch * (bits / 8));
      wfx.Format.nAvgBytesPerSec = rate * wfx.Format.nBlockAlign;
      wfx.Format.cbSize = 22;
      wfx.wValidBitsPerSample = bits;
      wfx.dwChannelMask = ch >= 2 ? 3u : 4u; // FL|FR or mono FC
      wfx.SubFormat = IeeeFloat;
      int size = Marshal.SizeOf(typeof(WAVEFORMATEXTENSIBLE));
      IntPtr p = Marshal.AllocHGlobal(size);
      try {
        Marshal.StructureToPtr(wfx, p, false);
        var cfg = (IPolicyConfig)new CPolicyConfigClient();
        return cfg.SetDeviceFormat(deviceId, p, p);
      } finally {
        Marshal.FreeHGlobal(p);
      }
    }
  }
}
"@ -ErrorAction Stop
    } catch {
        if ($_.Exception.Message -notlike '*already exists*') {
            return [pscustomobject]@{ Ok = $false; Message = "Add-Type failed: $($_.Exception.Message)"; Messages = @() }
        }
    }

    $devs = Find-SteamStreamingMicDevices -AllStates
    $targets = @()
    foreach ($ep in @($devs.CaptureAll)) {
        if ($ep.IsSteamVac) { $targets += [pscustomobject]@{ Flow = 'Capture'; Ep = $ep } }
    }
    foreach ($ep in @($devs.RenderAll)) {
        $blob = @($ep.FriendlyName, $ep.DeviceDesc, $ep.InterfaceName) -join ' '
        if ($blob -like '*Steam Streaming Speakers*') { continue }
        if ($ep.IsSteamVac) { $targets += [pscustomobject]@{ Flow = 'Render'; Ep = $ep } }
    }

    if ($targets.Count -eq 0) {
        return [pscustomobject]@{
            Ok       = $false
            Message  = 'No Steam Streaming Microphone VAC endpoints found (capture/render). VB-Cable was not modified.'
            Messages = @()
        }
    }

    $okCount = 0
    foreach ($t in $targets) {
        $ep = $t.Ep
        $key = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\$($t.Flow)\$($ep.Id)"
        try {
            Set-ItemProperty -LiteralPath $key -Name 'DeviceState' -Value 1 -Type DWord -Force -ErrorAction SilentlyContinue
        } catch { }
        try {
            $hr = [NextGpuVacFormat.Format]::SetStereoFloat48k($ep.Id, [uint32]$SampleRate, [uint16]$Channels, [uint16]$BitsPerSample)
            if ($hr -eq 0) {
                $okCount++
                [void]$messages.Add("OK $($t.Flow) '$($ep.Name)' -> ${Channels}ch/${BitsPerSample}bit/${SampleRate}Hz float")
            } else {
                [void]$messages.Add("FAIL $($t.Flow) '$($ep.Name)' SetDeviceFormat HRESULT=0x$($hr.ToString('X8'))")
            }
        } catch {
            [void]$messages.Add("FAIL $($t.Flow) '$($ep.Name)': $($_.Exception.Message)")
        }
    }

    $ok = ($okCount -gt 0)
    return [pscustomobject]@{
        Ok       = $ok
        Message  = if ($ok) {
            "Steam VAC format set on $okCount endpoint(s): ${Channels}ch / ${BitsPerSample}-bit / ${SampleRate} Hz (VB-Cable untouched)"
        } else {
            'Failed to set Steam VAC shared format'
        }
        Messages = @($messages)
        Count    = $okCount
    }
}
