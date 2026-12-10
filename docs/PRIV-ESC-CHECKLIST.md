# Privilege-escalation checklist (ops)

Companion to [SECURITY-HARDENING-DECISIONS.md](SECURITY-HARDENING-DECISIONS.md). Scripts live under `scripts/runtime` and `scripts/appcontrol`. Use the NextGPU Controller **Security** page.

| ID | Control | Script / action | Owner |
| -- | ------- | --------------- | ----- |
| A8 | Pipe allowlist | Service F-01–F-03 + `session-appid.txt` | Eng |
| A9 | Sunshine | `Lock-SunshineSecurity.ps1` | Ops |
| A10 | UAC user elevate off | `Set-NextGpuRentalUacPolicy.ps1` | Ops |
| A12 | Service path ACL | `Lock-NextGpuServicePaths.ps1` | Ops |
| C2 | Per-host Admin secret | `New-NextGpuPerHostAdminSecret.ps1` | Ops |
| 1a | Session AppID | `Set-NextGpuSessionAppId.ps1` | Eng |
| 1a+ | Pre-session verify | `Invoke-PreSessionVerify.ps1` | Eng |
| 1c | nextGPU-steam | `Install-NextGpuSteamUser.ps1` + `Grant-SteamLibrarySteamUserAcl.ps1` | Eng |
| 1c+ | No interactive Admin | `Set-NextGpuDenyInteractiveLogon.ps1 -Apply` (safeguards); `-Clear` unlock | Ops |
| 1d | IFEO from allowlist | `Sync-NextGpuGameIfeoFromAllowlist.ps1` / Security **2.7**; per-EXE `Register-NextGpuGameIfeo.ps1`; recursion-safe spawn still open | Eng |
| 2b/2b+/4 | AppLocker: Allow=Administrators; Deny=`nextGPU`; exclude `NextGPU-Admin` shells | `Apply-NextGpuAppControl.ps1` | Ops |
| break-glass | Clear AppLocker if locked out | `Clear-NextGpuAppControl.ps1` or WinRE `Recover-AppLocker-WinRE.cmd` | Ops |
| break-glass | Boot+5min full Security rollback (RDP-only) | `Register-NextGpuSecurityRollbackTask.ps1` + `Invoke-NextGpuSecurityRollback.ps1` (Security → Status → Backup) | Ops |
| CLM | PowerShell CLM for nextGPU | `Enable-NextGpuConstrainedLanguage.ps1` | Ops |
| A6 | Misconfig scan | Run Sysinternals accesschk against service bins on gold image | Ops |
| A5 | Driver blocklist | Keep Microsoft vulnerable driver blocklist enabled (HVCI/CI) | Ops |
| A4 | OS patch | Monthly cumulative update window | Ops |

## P2 commands (gold image)

```text
# Vulnerable driver blocklist (CI)
reg query HKLM\SYSTEM\CurrentControlSet\Control\CI\Config /v VulnerableDriverBlocklistEnable

# Example accesschk (install separately; not bundled)
accesschk.exe -accepteula -uwcqv Users *
```

## WDAC

Option 13 (Managed Installer) and publisher/path UMCI are gold-image policies (`CiTool` / signed policy). One reboot when first enabled. Do not hash-allow each Steam game update.

## Won't do

Hash-per-game WDAC, MI on Steam.exe, Launch Options as enforcement, process watchdog, fleet steamcmd owner as default update.
