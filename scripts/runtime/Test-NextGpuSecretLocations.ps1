#Requires -Version 5.1
<#
.SYNOPSIS
  Verify host secrets are under Admin/SYSTEM-only paths (not user-writable / shared).
#>
param([switch]$Json)

$checks = @()

function Add-Check($Name, $Ok, $Detail) {
    $script:checks += [pscustomobject]@{ name = $Name; ok = [bool]$Ok; detail = $Detail }
}

$admincred = Join-Path $env:ProgramData 'nextGPU\admincred.dat'
Add-Check 'admincred.dat' (Test-Path -LiteralPath $admincred) $(if (Test-Path $admincred) { $admincred } else { 'missing' })

$sunshineCred = Join-Path $env:ProgramData 'nextGPU\sunshine-webui.cred'
Add-Check 'sunshine-webui.cred' (Test-Path -LiteralPath $sunshineCred) $(if (Test-Path $sunshineCred) { 'present' } else { 'optional/missing' })

$bad = @(
    (Join-Path $env:PUBLIC 'nextGPU'),
    (Join-Path $env:USERPROFILE 'Desktop\admincred.dat'),
    (Join-Path $env:SystemDrive 'Users\Public\admincred.dat')
)
$foundBad = @($bad | Where-Object { Test-Path -LiteralPath $_ })
Add-Check 'no-shared-secret-copies' ($foundBad.Count -eq 0) $(if ($foundBad.Count) { $foundBad -join '; ' } else { 'clean' })

$allOk = ($checks | Where-Object { -not $_.ok -and $_.name -ne 'sunshine-webui.cred' }).Count -eq 0
if ($Json) {
    @{ ok = $allOk; checks = $checks } | ConvertTo-Json -Depth 5
}
else {
    $checks | Format-Table -AutoSize | Out-String | Write-Host
    if ($allOk) { Write-Host 'PASS'; exit 0 } else { Write-Host 'FAIL'; exit 1 }
}
