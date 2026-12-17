#Requires -Version 5.1
<#
.SYNOPSIS
  Pre-session verify gate. Fail ⇒ do not admit rental.
#>
param(
    [switch]$StatusOnly,
    [switch]$RefreshBaseline,
    [switch]$Json
)

$ErrorActionPreference = 'Continue'
$root = Join-Path $env:ProgramData 'nextGPU\verify'
New-Item -ItemType Directory -Force -Path $root | Out-Null
$baselinePath = Join-Path $root 'baseline.json'
$lastPath = Join-Path $root 'last-result.json'
$logDir = Join-Path $env:ProgramData 'nextGPU\logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null

. (Join-Path $PSScriptRoot 'Steam-LibraryAcl.ps1') -ErrorAction SilentlyContinue

$checks = New-Object System.Collections.Generic.List[object]

function Add-VCheck($Name, $Ok, $Detail) {
    [void]$checks.Add([pscustomobject]@{ name = $Name; ok = [bool]$Ok; detail = [string]$Detail })
}

# Principals
foreach ($u in @('nextGPU', 'NextGPU-Admin')) {
    $exists = $null -ne (Get-LocalUser -Name $u -ErrorAction SilentlyContinue)
    Add-VCheck "user:$u" $exists $(if ($exists) { 'present' } else { 'missing' })
}
$steamUser = Get-LocalUser -Name 'nextGPU-steam' -ErrorAction SilentlyContinue
Add-VCheck 'user:nextGPU-steam' ($null -ne $steamUser) $(if ($steamUser) { 'present' } else { 'missing (create in Wave 2)' })

# Secrets
$admincred = Join-Path $env:ProgramData 'nextGPU\admincred.dat'
Add-VCheck 'secret:admincred' (Test-Path -LiteralPath $admincred) $admincred

# UAC: same four values as the working host. EnableLUA=0 means UAC is off.
$uacKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
$uac = Get-ItemProperty -LiteralPath $uacKey -ErrorAction SilentlyContinue
$lua = if ($uac) { $uac.EnableLUA } else { $null }
$adminPrompt = if ($uac) { $uac.ConsentPromptBehaviorAdmin } else { $null }
$userPrompt = if ($uac) { $uac.ConsentPromptBehaviorUser } else { $null }
$secureDesktop = if ($uac) { $uac.PromptOnSecureDesktop } else { $null }
Add-VCheck 'uac:EnableLUA' ($lua -eq 0) "value=$lua"
Add-VCheck 'uac:ConsentPromptBehaviorAdmin' ($adminPrompt -eq 0) "value=$adminPrompt"
Add-VCheck 'uac:ConsentPromptBehaviorUser' ($userPrompt -eq 0) "value=$userPrompt"
Add-VCheck 'uac:PromptOnSecureDesktop' ($secureDesktop -eq 0) "value=$secureDesktop"

# Steam library roots fingerprint
$roots = @()
try {
    if (Get-Command Resolve-SteamLibraryRoots -ErrorAction SilentlyContinue) {
        $roots = @(Resolve-SteamLibraryRoots)
    }
}
catch { }
$finger = @()
foreach ($r in $roots) {
    $common = Join-Path $r 'steamapps\common'
    if (Test-Path -LiteralPath $common) {
        $dirs = Get-ChildItem -LiteralPath $common -Directory -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Name
        $finger += [pscustomobject]@{ root = $r; games = @($dirs) }
    }
}
$fingerJson = ($finger | ConvertTo-Json -Compress -Depth 5)

if ($RefreshBaseline) {
    @{ updated = (Get-Date).ToString('o'); libraries = $finger } | ConvertTo-Json -Depth 6 |
        Set-Content -LiteralPath $baselinePath -Encoding UTF8
    Add-VCheck 'baseline:refresh' $true $baselinePath
}

$baselineOk = $true
$baselineDetail = 'no baseline yet'
if (Test-Path -LiteralPath $baselinePath) {
    try {
        $base = Get-Content -LiteralPath $baselinePath -Raw | ConvertFrom-Json
        $baseJson = ($base.libraries | ConvertTo-Json -Compress -Depth 5)
        $baselineOk = ($baseJson -eq $fingerJson)
        $baselineDetail = if ($baselineOk) { 'match' } else { 'DRIFT vs baseline' }
    }
    catch {
        $baselineOk = $false
        $baselineDetail = $_.Exception.Message
    }
}
else {
    # First run: create baseline rather than fail forever
    @{ updated = (Get-Date).ToString('o'); libraries = $finger } | ConvertTo-Json -Depth 6 |
        Set-Content -LiteralPath $baselinePath -Encoding UTF8
    $baselineOk = $true
    $baselineDetail = 'baseline created'
}
Add-VCheck 'library:baseline' $baselineOk $baselineDetail

# Soft checks (warn only for overall gate: steam user may be missing until Wave 2)
$hardFails = @($checks | Where-Object {
        -not $_.ok -and $_.name -notmatch 'nextGPU-steam|baseline:refresh'
    })
# library drift is hard fail
$ok = ($hardFails | Where-Object { $_.name -ne 'user:nextGPU-steam' }).Count -eq 0
# steam-user missing is warn until created
$result = [pscustomobject]@{
    ok        = $ok
    timestamp = (Get-Date).ToString('o')
    checks    = @($checks)
}

$result | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $lastPath -Encoding UTF8

if ($Json -or $StatusOnly) {
    $result | ConvertTo-Json -Depth 6
}
else {
    $checks | Format-Table -AutoSize | Out-String | Write-Host
    if ($ok) { Write-Host 'PASS: pre-session verify'; exit 0 }
    Write-Host 'FAIL: pre-session verify'
    exit 1
}
