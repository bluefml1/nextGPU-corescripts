#Requires -Version 5.1
<#
.SYNOPSIS
  At logon: if rental-user-blocked.flag exists and this is the rental user, re-apply
  HKCU shell policies. NTFS denies are host-wide and persist from Set-NextGpuRentalUserBlock.ps1.
#>
[CmdletBinding()]
param(
    [string]$RentalUserName = 'nextGPU'
)

$ErrorActionPreference = 'SilentlyContinue'

$flagPath = Join-Path $env:ProgramData 'nextGPU\rental-user-blocked.flag'
$blocked = Test-Path -LiteralPath $flagPath
$user = $env:USERNAME

$explorer = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer'
$disallowKey = Join-Path $explorer 'DisallowRun'
$systemKey = 'HKCU:\Software\Policies\Microsoft\Windows\System'
$exes = @(
    'cmd.exe', 'powershell.exe', 'powershell_ise.exe', 'pwsh.exe',
    'wscript.exe', 'cscript.exe', 'mshta.exe', 'conhost.exe',
    'WindowsTerminal.exe', 'wt.exe', 'bash.exe', 'wsl.exe',
    'Taskmgr.exe', 'taskmgr.exe', 'regedit.exe', 'regedt32.exe'
)

function Clear-ShellBlock {
    if (Test-Path -LiteralPath $explorer) {
        foreach ($name in @('DisallowRun', 'NoRun', 'NoClose', 'NoTrayContextMenu')) {
            Remove-ItemProperty -LiteralPath $explorer -Name $name -ErrorAction SilentlyContinue
        }
    }
    if (Test-Path -LiteralPath $disallowKey) {
        Remove-Item -LiteralPath $disallowKey -Recurse -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath $systemKey) {
        foreach ($name in @('DisableCMD', 'DisableTaskMgr', 'DisableRegistryTools')) {
            Remove-ItemProperty -LiteralPath $systemKey -Name $name -ErrorAction SilentlyContinue
        }
    }
}

function Apply-ShellBlock {
    if (-not (Test-Path -LiteralPath $explorer)) {
        New-Item -Path $explorer -Force | Out-Null
    }
    Set-ItemProperty -LiteralPath $explorer -Name 'DisallowRun' -Value 1 -Type DWord -Force
    Set-ItemProperty -LiteralPath $explorer -Name 'NoRun' -Value 1 -Type DWord -Force
    Set-ItemProperty -LiteralPath $explorer -Name 'NoClose' -Value 1 -Type DWord -Force
    Set-ItemProperty -LiteralPath $explorer -Name 'NoTrayContextMenu' -Value 1 -Type DWord -Force
    if (Test-Path -LiteralPath $disallowKey) {
        Remove-Item -LiteralPath $disallowKey -Recurse -Force -ErrorAction SilentlyContinue
    }
    New-Item -Path $disallowKey -Force | Out-Null
    $i = 1
    foreach ($exe in $exes) {
        New-ItemProperty -LiteralPath $disallowKey -Name "$i" -PropertyType String -Value $exe -Force | Out-Null
        $i++
    }
    if (-not (Test-Path -LiteralPath $systemKey)) {
        New-Item -Path $systemKey -Force | Out-Null
    }
    Set-ItemProperty -LiteralPath $systemKey -Name 'DisableCMD' -Value 2 -Type DWord -Force
    Set-ItemProperty -LiteralPath $systemKey -Name 'DisableTaskMgr' -Value 1 -Type DWord -Force
    Set-ItemProperty -LiteralPath $systemKey -Name 'DisableRegistryTools' -Value 1 -Type DWord -Force
}

if ($user -ine $RentalUserName) {
    exit 0
}

if ($blocked) {
    # Shell/script lockdown only — do not stop Playnite/games.
    Apply-ShellBlock
}
else {
    Clear-ShellBlock
}

exit 0
