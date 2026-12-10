#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Grant nextGPU-steam Modify on approved Steam library dirs; deny NextGPURestricted (renter group)
  write and non-system drives so ACLs survive nextGPU user recreation.
  Also grants BUILTIN\Administrators Full on approved dirs when -IncludeAdmin.
#>
param(
    [string]$SteamUser = 'nextGPU-steam',
    [string]$Renter = 'nextGPU',
    [string]$RenterGroup = 'NextGPURestricted',
    [string]$AdminUser = 'NextGPU-Admin',
    [switch]$IncludeAdmin
)

. (Join-Path $PSScriptRoot 'Steam-LibraryAcl.ps1')

if (-not (Get-LocalUser -Name $SteamUser -ErrorAction SilentlyContinue)) {
    throw "User $SteamUser missing. Run Install-NextGpuSteamUser.ps1 first."
}

# Ensure renter group exists and contains $Renter so DENY ACEs survive user delete/recreate (new SID).
if (-not (Get-LocalGroup -Name $RenterGroup -ErrorAction SilentlyContinue)) {
    New-LocalGroup -Name $RenterGroup -Description 'Restricted rental accounts (group-based ACLs survive user recreation)' | Out-Null
}
if (Get-LocalUser -Name $Renter -ErrorAction SilentlyContinue) {
    $isMember = Get-LocalGroupMember -Group $RenterGroup -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match "(^|\\)$([regex]::Escape($Renter))$" }
    if (-not $isMember) {
        Add-LocalGroupMember -Group $RenterGroup -Member $Renter -ErrorAction SilentlyContinue
    }
}

$roots = @(Resolve-SteamLibraryRoots)
if ($roots.Count -eq 0) { throw 'No Steam library roots found.' }

foreach ($root in $roots) {
    $steamApps = Join-Path $root 'steamapps'
    $common = Join-Path $steamApps 'common'
    $games = @(Get-SteamApprovedGameDirs -LibraryRoot $root)
    Write-Host "Library $root ($($games.Count) game dirs)"

    if (Test-Path $common) {
        & icacls $common /deny "${SteamUser}:(AD)" /deny "${SteamUser}:(WD)" | Out-Host
        & icacls $common /deny "${RenterGroup}:(OI)(CI)(W,M,D,DC)" | Out-Host
    }
    foreach ($g in $games) {
        & icacls $g /grant:r "${SteamUser}:(OI)(CI)M" | Out-Host
        & icacls $g /deny "${RenterGroup}:(OI)(CI)(W,M,D)" | Out-Host
        if ($IncludeAdmin) {
            & icacls $g /grant:r "*S-1-5-32-544:(OI)(CI)F" | Out-Host
        }
    }
    foreach ($sub in @('downloading', 'temp', 'workshop')) {
        $p = Join-Path $steamApps $sub
        if (Test-Path $p) {
            & icacls $p /grant:r "${SteamUser}:(OI)(CI)M" | Out-Host
        }
    }
}

# Deny renter group ($RenterGroup) full access on all non-system fixed drives (e.g. Z:\, D:\, E:\)
# and on all non-system folders / other user profiles on C:\, leaving only C:\Users\$Renter usable.
if (Get-LocalGroup -Name $RenterGroup -ErrorAction SilentlyContinue) {
    $sysDrive = ($env:SystemDrive.TrimEnd('\')).ToUpperInvariant()
    $fixedDrives = @(Get-CimInstance Win32_LogicalDisk -Filter "DriveType=3" -ErrorAction SilentlyContinue)
    foreach ($d in $fixedDrives) {
        $dl = $d.DeviceID.ToUpperInvariant()
        if ($dl -eq $sysDrive) { continue }
        $driveRoot = "$dl\"
        Write-Host "Denying $RenterGroup full access on non-system drive $driveRoot"
        & icacls $driveRoot /deny "${RenterGroup}:(OI)(CI)F" /C | Out-Host
    }

    # On C:\Users, deny $RenterGroup on every other user profile (keep $Renter, Public, Default).
    $usersRoot = Join-Path "$sysDrive\" 'Users'
    $keepUserDirs = @($Renter, 'Public', 'Default', 'Default User', 'All Users')
    if (Test-Path -LiteralPath $usersRoot) {
        foreach ($dir in (Get-ChildItem -LiteralPath $usersRoot -Directory -Force -ErrorAction SilentlyContinue)) {
            if ($keepUserDirs -contains $dir.Name) { continue }
            Write-Host "Denying $RenterGroup full access on $($dir.FullName)"
            & icacls $dir.FullName /deny "${RenterGroup}:(OI)(CI)F" /C | Out-Host
        }
    }

    # On C:\ root, deny $RenterGroup on any custom top-level folders (keep OS/runtime folders so logon & launcher work).
    $keepSysDirs = @(
        'Windows', 'Program Files', 'Program Files (x86)', 'ProgramData', 'Users',
        'PerfLogs', 'Recovery', '$Recycle.Bin', 'System Volume Information',
        'MSOCache', 'Documents and Settings', 'OneDriveTemp', 'Config.Msi'
    )
    foreach ($dir in (Get-ChildItem -LiteralPath "$sysDrive\" -Directory -Force -ErrorAction SilentlyContinue)) {
        if ($keepSysDirs -contains $dir.Name) { continue }
        Write-Host "Denying $RenterGroup full access on $($dir.FullName)"
        & icacls $dir.FullName /deny "${RenterGroup}:(OI)(CI)F" /C | Out-Host
    }
}
Write-Host "Steam user library + $RenterGroup disk-deny ACL applied."
