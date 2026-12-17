# Steam-LibraryAcl.ps1
# NTFS ACL helpers for NextGPU Steam library rental.
#Requires -Version 5.1

function Get-NextGpuSteamAclGroupName {
    return 'NextGPUSteam'
}

function Ensure-NextGpuSteamAclGroup {
    <#
    .SYNOPSIS
        Keep a local group whose SID stays the same when nextGPU-steam is deleted and recreated.
        Steam and Playnite ACLs are granted to this group. The recreated account is added back.
    #>
    param(
        [string]$SteamUser = 'nextGPU-steam'
    )

    $group = Get-NextGpuSteamAclGroupName
    if (-not (Get-LocalGroup -Name $group -ErrorAction SilentlyContinue)) {
        New-LocalGroup -Name $group -Description 'ACL group for nextGPU-steam' | Out-Null
    }

    if (-not [string]::IsNullOrWhiteSpace($SteamUser) -and (Get-LocalUser -Name $SteamUser -ErrorAction SilentlyContinue)) {
        $already = $false
        foreach ($member in @(Get-LocalGroupMember -Group $group -ErrorAction SilentlyContinue)) {
            if ($member.Name -match "(^|\\)$([regex]::Escape($SteamUser))$") {
                $already = $true
                break
            }
        }
        if (-not $already) {
            Add-LocalGroupMember -Group $group -Member $SteamUser -ErrorAction Stop
        }
    }

    return $group
}

function Resolve-NextGpuSteamAclPrincipal {
    param(
        [string]$SteamUser = 'nextGPU-steam'
    )

    $group = Get-NextGpuSteamAclGroupName
    if ($SteamUser -eq $group) {
        $null = Ensure-NextGpuSteamAclGroup -SteamUser 'nextGPU-steam'
        return $group
    }
    return (Ensure-NextGpuSteamAclGroup -SteamUser $SteamUser)
}

function Join-SteamFsPath {
    # Join-Path throws DriveNotFoundException when the drive letter is absent (PS 5.1).
    # libraryfolders.vdf often still lists unplugged / remapped drives (e.g. O:\SteamLibrary).
    param(
        [Parameter(Mandatory)][string]$Parent,
        [Parameter(Mandatory)][string]$Child
    )
    return [System.IO.Path]::Combine($Parent.TrimEnd('\', '/'), $Child)
}

function Test-SteamFsPathExists {
    param(
        [Parameter(Mandatory)][string]$Path,
        [ValidateSet('Any', 'Container', 'Leaf')]
        [string]$PathType = 'Any'
    )
    if ([string]::IsNullOrWhiteSpace($Path)) { return $false }
    try {
        switch ($PathType) {
            'Container' { return [System.IO.Directory]::Exists($Path) }
            'Leaf' { return [System.IO.File]::Exists($Path) }
            default {
                return [System.IO.Directory]::Exists($Path) -or [System.IO.File]::Exists($Path)
            }
        }
    } catch {
        return $false
    }
}

function Test-IsSteamClientInstallPath {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) { return $false }
    $p = $Path.TrimEnd('\')
    if ($p.Length -lt 3) { return $false }  # reject bare drive roots like Z:
    if (-not (Test-SteamFsPathExists -Path $p -PathType Container)) { return $false }
    return (Test-SteamFsPathExists -Path (Join-SteamFsPath $p 'steam.exe') -PathType Leaf) -or
        (Test-SteamFsPathExists -Path (Join-SteamFsPath $p 'steamapps') -PathType Container)
}

function Get-SteamInstallPath {
    $paths = New-Object System.Collections.Generic.List[string]
    foreach ($hive in @(
            @{ Hive = 'HKLM'; Key = 'HKLM:\Software\Valve\Steam' },
            @{ Hive = 'HKCU'; Key = 'HKCU:\Software\Valve\Steam' }
        )) {
        try {
            $p = (Get-ItemProperty -LiteralPath $hive.Key -Name InstallPath -ErrorAction SilentlyContinue).InstallPath
            if ($p -and (Test-IsSteamClientInstallPath -Path $p)) {
                [void]$paths.Add([System.IO.Path]::GetFullPath($p.TrimEnd('\')))
            }
        } catch { }
    }
    if ($paths.Count -eq 0) { return $null }
    return @($paths | Sort-Object -Unique)[0]
}

function Read-SteamLibraryFolderPathsFromVdf {
    param([Parameter(Mandatory)][string]$VdfPath)

    if (-not (Test-Path -LiteralPath $VdfPath)) { return @() }
    $content = Get-Content -LiteralPath $VdfPath -Raw -ErrorAction SilentlyContinue
    if ([string]::IsNullOrWhiteSpace($content)) { return @() }

    $found = New-Object System.Collections.Generic.List[string]
    foreach ($m in [regex]::Matches($content, '"path"\s+"([^"]+)"')) {
        $raw = $m.Groups[1].Value
        $raw = $raw -replace '\\\\', '\'
        [void]$found.Add($raw.TrimEnd('\'))
    }
    return @($found | Select-Object -Unique)
}

function ConvertTo-SteamLibraryRootPath {
    param([Parameter(Mandatory)][string]$Candidate)

    $p = $Candidate.TrimEnd('\')
    if (Test-SteamFsPathExists -Path (Join-SteamFsPath $p 'steamapps') -PathType Container) { return $p }
    if ($p -match '\\steamapps\\?$') {
        try { return (Split-Path -LiteralPath $p -Parent) } catch { return $p }
    }
    return $p
}

function Get-SteamLibraryRootsFromCommonFolders {
    $roots = New-Object System.Collections.Generic.List[string]
    try {
        $drives = Get-PSDrive -PSProvider FileSystem -ErrorAction SilentlyContinue |
            Where-Object { $_.Free -ge 0 } |
            ForEach-Object { $_.Root.TrimEnd('\') }
    } catch {
        $drives = @("$($env:SystemDrive.TrimEnd('\'))")
    }

    $suffixes = @(
        'SteamLibrary',
        'Steam'
    )
    foreach ($drive in $drives) {
        foreach ($suffix in $suffixes) {
            $candidate = Join-Path $drive $suffix
            $common = Join-Path (Join-Path $candidate 'steamapps') 'common'
            if (Test-Path -LiteralPath $common) {
                [void]$roots.Add([System.IO.Path]::GetFullPath($candidate))
            }
        }
    }
    return @($roots | Sort-Object -Unique)
}

function Resolve-SteamLibraryRoots {
    $roots = New-Object System.Collections.Generic.List[string]

    $install = Get-SteamInstallPath
    if ($install) {
        $installRoot = ConvertTo-SteamLibraryRootPath -Candidate $install
        if (Test-SteamFsPathExists -Path (Join-SteamFsPath $installRoot 'steamapps') -PathType Container) {
            [void]$roots.Add($installRoot)
        }
        foreach ($rel in @(
                (Join-SteamFsPath $install 'config\libraryfolders.vdf'),
                (Join-SteamFsPath $install 'steamapps\libraryfolders.vdf')
            )) {
            foreach ($pathEntry in (Read-SteamLibraryFolderPathsFromVdf -VdfPath $rel)) {
                $root = ConvertTo-SteamLibraryRootPath -Candidate $pathEntry
                if (Test-SteamFsPathExists -Path (Join-SteamFsPath $root 'steamapps') -PathType Container) {
                    [void]$roots.Add($root)
                }
            }
        }
    }

    foreach ($discovered in (Get-SteamLibraryRootsFromCommonFolders)) {
        [void]$roots.Add($discovered)
    }

    $unique = @(
        $roots |
            ForEach-Object {
                try { [System.IO.Path]::GetFullPath($_.TrimEnd('\')) }
                catch { $_.TrimEnd('\') }
            } |
            Where-Object { -not [string]::IsNullOrWhiteSpace($_) -and $_.Length -ge 3 } |
            Sort-Object -Unique
    )
    return $unique
}

function Invoke-SteamLibraryIcacls {
    param(
        [Parameter(Mandatory)][string[]]$Arguments,
        [switch]$WhatIf
    )

    $quoted = foreach ($a in $Arguments) {
        if ($a -match '\s') { '"' + $a + '"' } else { $a }
    }
    Write-Host ('> icacls.exe ' + ($quoted -join ' '))

    if ($WhatIf) { return $true }

    # Native icacls writes failures to stderr; under $ErrorActionPreference=Stop that becomes terminating.
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & icacls.exe @Arguments 2>&1
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $prev
    }
    foreach ($line in @($output)) {
        $text = "$line"
        if ($text.Trim()) { Write-Host "  $text" }
    }
    return ($code -eq 0)
}

function Grant-SteamLibrarySteamUserAcl {
    <#
    .SYNOPSIS
        Leave existing Steam library permissions in place.
        Deny NextGPUSteam the right to create a new game folder or file in steamapps\common.
        nextGPU-steam is a member of that group, so the deny survives account recreation.
    #>
    param(
        [Parameter(Mandatory)][string]$LibraryRoot,
        [Parameter(Mandatory)][string]$SteamUser
    )

    $SteamUser = Resolve-NextGpuSteamAclPrincipal -SteamUser $SteamUser
    $LibraryRoot = $LibraryRoot.TrimEnd('\')
    $steamApps = Join-Path $LibraryRoot 'steamapps'
    $common = Join-Path $steamApps 'common'
    $ok = $true

    if (-not (Test-Path -LiteralPath $steamApps)) {
        Write-Host "steamapps folder missing under $LibraryRoot"
        return $false
    }

    Write-Host "Grant-SteamLibrarySteamUserAcl: library root $LibraryRoot user=$SteamUser"

    if (Test-Path -LiteralPath $common) {
        Write-Host "Denying new game folders and files in common for $SteamUser..."
        if (-not (Invoke-SteamLibraryIcacls -Arguments @($common, '/deny', "${SteamUser}:(AD)"))) { $ok = $false }
        if (-not (Invoke-SteamLibraryIcacls -Arguments @($common, '/deny', "${SteamUser}:(WD)"))) { $ok = $false }
    }
    else {
        Write-Host "Warning: common folder not found: $common"
    }

    return $ok
}

function Grant-SteamClientSteamUserAcl {
    <#
    .SYNOPSIS
        Leave existing Steam client permissions in place.
        Deny NextGPUSteam write on libraryfolders.vdf so a new library cannot be added.
    #>
    param(
        [Parameter(Mandatory)][string]$SteamInstallPath,
        [Parameter(Mandatory)][string]$SteamUser
    )

    $SteamUser = Resolve-NextGpuSteamAclPrincipal -SteamUser $SteamUser
    $SteamInstallPath = $SteamInstallPath.TrimEnd('\')
    if (-not (Test-Path -LiteralPath $SteamInstallPath)) {
        Write-Host "Steam client folder missing: $SteamInstallPath"
        return $false
    }

    $ok = $true
    $vdf = Join-Path $SteamInstallPath 'config\libraryfolders.vdf'
    if (Test-Path -LiteralPath $vdf) {
        Write-Host "Denying write for $SteamUser on $vdf"
        $null = Invoke-SteamLibraryIcacls -Arguments @($vdf, '/remove:d', $SteamUser)
        if (-not (Invoke-SteamLibraryIcacls -Arguments @($vdf, '/deny', "${SteamUser}:(W)"))) { $ok = $false }
    }
    else {
        Write-Host "libraryfolders.vdf not found: $vdf"
    }
    return $ok
}
