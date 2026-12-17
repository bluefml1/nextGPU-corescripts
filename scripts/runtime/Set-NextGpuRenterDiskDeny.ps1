#Requires -RunAsAdministrator
#Requires -Version 5.1
<#
.SYNOPSIS
  Fast disk deny for the rental user. Denies NextGPURestricted full access on
  non-system fixed drives by writing one inheriting ACE on each drive root.
  Skips the system drive and the renter storage drive U:.
#>
param(
    [string]$Renter = 'nextGPU',
    [string]$RenterGroup = 'NextGPURestricted',
    [string]$StorageDrive = 'U:'
)

$ErrorActionPreference = 'Stop'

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

$sysDrive = ($env:SystemDrive.TrimEnd('\')).ToUpperInvariant()
$storageDrive = $StorageDrive.Trim().TrimEnd('\').ToUpperInvariant()
if ($storageDrive -notmatch '^[A-Z]:$') {
    throw "Storage drive must be a letter such as U:. Got '$StorageDrive'."
}

# A previous combined 2.2 run could deny U: while that storage drive was mounted.
$storageRoot = "$storageDrive\"
if (Test-Path -LiteralPath $storageRoot) {
    Write-Host "Leaving renter storage $storageRoot usable. Removing $RenterGroup deny if present."
    & icacls.exe $storageRoot /remove:d $RenterGroup /C | Out-Host
}

$denied = 0
$fixedDrives = @(Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' -ErrorAction SilentlyContinue)
foreach ($d in $fixedDrives) {
    $dl = $d.DeviceID.ToUpperInvariant()
    if ($dl -eq $sysDrive) { continue }
    if ($dl -eq $storageDrive) {
        Write-Host "Skip renter storage drive $dl"
        continue
    }
    $driveRoot = "$dl\"
    Write-Host "Denying $RenterGroup full access on $driveRoot"
    & icacls.exe $driveRoot /deny "${RenterGroup}:(OI)(CI)F" /C | Out-Host
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "Disk deny did not fully apply on $driveRoot"
        continue
    }
    $denied++
}

# On C:\Users, deny other user profiles. Keep the renter profile usable.
$usersRoot = Join-Path "$sysDrive\" 'Users'
$keepUserDirs = @($Renter, 'Public', 'Default', 'Default User', 'All Users')
if (Test-Path -LiteralPath $usersRoot) {
    foreach ($dir in (Get-ChildItem -LiteralPath $usersRoot -Directory -Force -ErrorAction SilentlyContinue)) {
        if ($keepUserDirs -contains $dir.Name) { continue }
        Write-Host "Denying $RenterGroup full access on $($dir.FullName)"
        & icacls.exe $dir.FullName /deny "${RenterGroup}:(OI)(CI)F" /C | Out-Host
    }
}

# Custom top-level folders on C:\. OS folders stay reachable for logon and the launcher.
$keepSysDirs = @(
    'Windows', 'Program Files', 'Program Files (x86)', 'ProgramData', 'Users',
    'PerfLogs', 'Recovery', '$Recycle.Bin', 'System Volume Information',
    'MSOCache', 'Documents and Settings', 'OneDriveTemp', 'Config.Msi'
)
foreach ($dir in (Get-ChildItem -LiteralPath "$sysDrive\" -Directory -Force -ErrorAction SilentlyContinue)) {
    if ($keepSysDirs -contains $dir.Name) { continue }
    Write-Host "Denying $RenterGroup full access on $($dir.FullName)"
    & icacls.exe $dir.FullName /deny "${RenterGroup}:(OI)(CI)F" /C | Out-Host
}

Write-Host "Disk deny applied on $denied non-system drive(s). Skipped $sysDrive and renter storage $storageDrive."
Write-Host "C:\Users\$Renter stays usable. Sign out and back in if nextGPU is already logged on."
