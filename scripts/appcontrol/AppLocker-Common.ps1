#Requires -Version 5.1
<#
.SYNOPSIS
  Shared helpers for AppLocker scripts: force Windows PowerShell 5.1 Desktop + AppLocker module.
.NOTES
  Set-AppLockerPolicy lives only in the AppLocker module (Windows PowerShell Desktop).
  PowerShell 7 (pwsh) never has it — re-launch under System32\WindowsPowerShell\v1.0\powershell.exe.
#>

function Get-NextGpuWindowsPowerShell51Path {
    Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
}

function Test-NextGpuIsWindowsPowerShell51Desktop {
    if ($PSVersionTable.PSEdition -eq 'Core') { return $false }
    if ($PSVersionTable.PSVersion.Major -ge 6) { return $false }
    try {
        $path = (Get-Process -Id $PID -ErrorAction Stop).Path
        if ($path -and ($path -like '*\pwsh.exe')) { return $false }
    }
    catch { }
    return $true
}

<#
.SYNOPSIS
  If this process is pwsh / PS Core, re-invoke the caller's script under Windows PowerShell 5.1 and exit.
#>
function Invoke-NextGpuRequireWindowsPowerShell51 {
    param(
        [Parameter(Mandatory)]
        [string]$ScriptPath,
        [hashtable]$BoundParameters = @{}
    )

    if ($env:NEXTGPU_FORCE_PS51 -eq '1') { return }
    if (Test-NextGpuIsWindowsPowerShell51Desktop) { return }

    $winPs = Get-NextGpuWindowsPowerShell51Path
    if (-not (Test-Path -LiteralPath $winPs)) {
        throw "Windows PowerShell 5.1 not found at '$winPs'. AppLocker scripts require Desktop edition."
    }

    Write-Host "[*] Re-launching under Windows PowerShell 5.1: $winPs" -ForegroundColor Yellow

    $argList = [System.Collections.Generic.List[string]]::new()
    $argList.Add('-NoLogo')
    $argList.Add('-NoProfile')
    $argList.Add('-ExecutionPolicy')
    $argList.Add('Bypass')
    $argList.Add('-File')
    $argList.Add($ScriptPath)

    foreach ($key in $BoundParameters.Keys) {
        $val = $BoundParameters[$key]
        if ($val -is [System.Management.Automation.SwitchParameter]) {
            if ($val.IsPresent) { $argList.Add("-$key") }
            continue
        }
        if ($val -is [bool]) {
            if ($val) { $argList.Add("-$key") }
            continue
        }
        $argList.Add("-$key")
        $argList.Add([string]$val)
    }

    # Single argument string: PS 5.1 Start-Process joins string[] poorly for paths with spaces.
    $quoted = foreach ($a in $argList) {
        if ($null -eq $a) { '""'; continue }
        $s = [string]$a
        if ($s -match '[\s"]') { '"' + ($s -replace '"', '""') + '"' } else { $s }
    }
    $argLine = $quoted -join ' '

    $prev = $env:NEXTGPU_FORCE_PS51
    $env:NEXTGPU_FORCE_PS51 = '1'
    try {
        $p = Start-Process -FilePath $winPs -ArgumentList $argLine -Wait -PassThru -NoNewWindow
        exit $p.ExitCode
    }
    finally {
        if ($null -eq $prev) { Remove-Item Env:\NEXTGPU_FORCE_PS51 -ErrorAction SilentlyContinue }
        else { $env:NEXTGPU_FORCE_PS51 = $prev }
    }
}

<#
.SYNOPSIS
  Import AppLocker module or throw a clear SKU / host error.
#>
function Import-NextGpuAppLockerModule {
    if (Get-Command Set-AppLockerPolicy -ErrorAction SilentlyContinue) {
        return
    }

    $mod = Get-Module -ListAvailable -Name AppLocker | Select-Object -First 1
    if ($mod) {
        Import-Module AppLocker -ErrorAction Stop
        if (Get-Command Set-AppLockerPolicy -ErrorAction SilentlyContinue) {
            return
        }
    }

    $product = '(unknown)'
    try {
        $product = (Get-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -ErrorAction Stop).ProductName
    }
    catch { }

    $winPs = Get-NextGpuWindowsPowerShell51Path
    throw @"
Set-AppLockerPolicy is not available in this PowerShell session.

Host: PS $($PSVersionTable.PSVersion) edition=$($PSVersionTable.PSEdition)
OS:   $product
Need: Windows PowerShell 5.1 Desktop ($winPs) AND the AppLocker module
      (typically Windows Enterprise / Education / Server).

Fix:
  1) Run: & '$winPs' -NoProfile -ExecutionPolicy Bypass -File '<this-script>.ps1' ...
  2) If module still missing, use an Enterprise/Education/Server image for rental hosts.
"@
}
