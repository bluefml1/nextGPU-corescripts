#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Apply the previous NextGPU-Admin Steam library ACL to nextGPU-steam, and deny
  NextGPURestricted (renter group) write and non-system drives so ACLs survive
  nextGPU user recreation. Also grants BUILTIN\Administrators Full on approved
  dirs when -IncludeAdmin.
#>
param(
    [string]$SteamUser = 'nextGPU-steam',
    [string]$Renter = 'nextGPU',
    [string]$RenterGroup = 'NextGPURestricted',
    [string]$AdminUser = 'NextGPU-Admin',
    [switch]$IncludeAdmin,
    # Operator re-apply after a new Steam game is installed. Grants the current
    # library folders to NextGPUSteam and leaves the 2.2 disk deny unchanged.
    [switch]$UpdateNewGames
)

. (Join-Path $PSScriptRoot 'Steam-LibraryAcl.ps1')

if (-not (Get-LocalUser -Name $SteamUser -ErrorAction SilentlyContinue)) {
    throw "User $SteamUser missing. Run Install-NextGpuSteamUser.ps1 first."
}

$steamAclGroup = Ensure-NextGpuSteamAclGroup -SteamUser $SteamUser
Write-Host "Steam ACL principal is group $steamAclGroup (member $SteamUser). Group SID stays valid after $SteamUser is recreated."

# Ensure renter group exists and contains $Renter so DENY ACEs survive user delete/recreate (new SID).
if (-not (Get-LocalGroup -Name $RenterGroup -ErrorAction SilentlyContinue)) {
    New-LocalGroup -Name $RenterGroup -Description 'nextGPU rental restricted access' | Out-Null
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

$steamInstall = Get-SteamInstallPath
if ($steamInstall) {
    if (-not (Grant-SteamClientSteamUserAcl -SteamInstallPath $steamInstall -SteamUser $SteamUser)) {
        Write-Host "WARN: Steam client ACL for $SteamUser did not fully apply on $steamInstall"
    }
}
else {
    Write-Host 'WARN: Steam install path not found; skipping Steam client ACL.'
}

foreach ($root in $roots) {
    Write-Host "Library $root"
    if (-not (Grant-SteamLibrarySteamUserAcl -LibraryRoot $root -SteamUser $SteamUser -RenterGroup $RenterGroup -IncludeAdmin:$IncludeAdmin)) {
        Write-Host "WARN: Steam library ACL for $SteamUser did not fully apply on $root"
    }
}

if ($UpdateNewGames) {
    Write-Host "Steam user library ACL updated for current games. Disk deny for $RenterGroup was left unchanged."
    exit 0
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
