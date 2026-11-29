#Requires -Version 5.1
<#
.SYNOPSIS
    Per-logon UI policy: block shutdown/restart/sign-out for all users except NextGPU-Authority.
    Invoked by scheduled task "nextGPU-ShutdownPolicyLogon".
#>
[CmdletBinding()]
param(
    [string]$AuthorityAccountName = 'NextGPU-Authority'
)

$ErrorActionPreference = 'SilentlyContinue'

$explorerPolicy = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer'
$systemPolicy = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\System'
foreach ($path in @($explorerPolicy, $systemPolicy)) {
    if (-not (Test-Path -LiteralPath $path)) {
        New-Item -Path $path -Force | Out-Null
    }
}

$user = $env:USERNAME
if ($user -ieq $AuthorityAccountName) {
    foreach ($name in @('NoClose', 'NoStartMenuSubItems', 'NoLogoff', 'StartMenuLogOff')) {
        Remove-ItemProperty -LiteralPath $explorerPolicy -Name $name -ErrorAction SilentlyContinue
    }
    Remove-ItemProperty -LiteralPath $systemPolicy -Name 'NoLogoff' -ErrorAction SilentlyContinue
} else {
    Set-ItemProperty -LiteralPath $explorerPolicy -Name 'NoClose' -Value 1 -Type DWord -Force
    # Hides Shut down / Restart / Sleep on Start menu and Win+X power menu (legacy policy).
    Set-ItemProperty -LiteralPath $explorerPolicy -Name 'NoStartMenuSubItems' -Value 1 -Type DWord -Force
    # Hide Sign out / Log off on Start.
    Set-ItemProperty -LiteralPath $explorerPolicy -Name 'NoLogoff' -Value 1 -Type DWord -Force
    Set-ItemProperty -LiteralPath $explorerPolicy -Name 'StartMenuLogOff' -Value 1 -Type DWord -Force
    # Hide Sign out on Ctrl+Alt+Del.
    Set-ItemProperty -LiteralPath $systemPolicy -Name 'NoLogoff' -Value 1 -Type DWord -Force
}

exit 0
