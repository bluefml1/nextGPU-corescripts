# Security setup guide (NextGPU rental host)

| Field | Value |
| ----- | ----- |
| **Audience** | Ops / host setup |
| **UI** | NextGPU App → **Security** page |
| **Decisions** | [SECURITY-HARDENING-DECISIONS.md](SECURITY-HARDENING-DECISIONS.md) |

Apply tabs **in order**: **1 Host → 2 Steam → 4 Verify**.  
Tab **3 App control** is shown but **unavailable** (skip it).  
Run elevated as an **Administrators** member (e.g. renamed **NextGPU-Authority**). Do **not** use **NextGPU-Admin** for interactive setup.

<!-- SECTION:status -->
## Status (overview)

Use this tab after other steps — it does not harden the host by itself.

1. Run **Refresh status** (pre-session checks → `last-result.json`).
2. Click **Update chips** — Sunshine / UAC / Verify should move toward **Pass**.
3. Open security logs if a step failed.

**Pass criteria before admitting a renter**

- Sunshine chip **Pass** (Web UI secret present under ProgramData).
- UAC chip **Pass** (`EnableLUA = 0`, `ConsentPromptBehaviorAdmin = 0`, `ConsentPromptBehaviorUser = 0`, `PromptOnSecureDesktop = 0`). Reboot if `EnableLUA` was `1`.
- Verify chip **Pass** (pre-session verify OK).

Related: Status tab actions only. Full gate is **4. Verify**.
<!-- /SECTION:status -->

<!-- SECTION:host -->
## 1. Host (P0)

Goal: accounts, NextGPUService, UAC, and lock-screen hide.

### 1A — Accounts

| Step | Action | Notes |
| ---- | ------ | ----- |
| **1.1** | Setup NextGPU-Admin | Creates elevate account + `admincred.dat` (DPAPI). Password dialog. |
| **1.2** | Create nextGPU-steam | Non-admin Steam identity; secret in `steam-user.cred`. |
| **1.3** | Create / repair nextGPU | Renter account; added to **NextGPURestricted**. No password (same as RegisterMachine). |

### 1B — NextGPU Service

| Step | Action | Notes |
| ---- | ------ | ----- |
| **1.4** | Install / re-register NextGPUService | Pipe elevate + Steam launch. Status should become **Running**. |

Use Start/Stop/Restart only for ops. Open the dedicated Service page for smoke tests / companions.

### 1C — UAC & lock screen

| Step | Action | Notes |
| ---- | ------ | ----- |
| **1.8** | Apply rental UAC policy | Same four UAC values as the working host. UAC is off. Reboot if UAC was on. |
| **1.11** | Hide setup accounts on lock screen | `-Apply`: hide NextGPU-Admin / nextGPU-steam / NextGPU-Authority on sign-in. Keeps NextGPU-Admin interactive/RDP so Service elevate works. Requires **NextGPU-Authority** (or another admin). |
| **1.11b** | Clear lock-screen hide / recovery | Unhide users and restore rights if locked out. |
| **1.11c** | Show lock-screen / RDP / shutdown status | Inspect USER_RIGHTS and SpecialAccounts. |

**Done when:** Service running, UAC chip Pass (or near); setup accounts hidden on the lock screen (Authority still usable for ops).
<!-- /SECTION:host -->

<!-- SECTION:steam -->
## 2. Steam & session

Goal: Steam runs as **nextGPU-steam**; renter has no useful library rights. NextGPU-Admin interactive/RDP deny is Host **1.11** (Apply after Authority exists; Clear = recovery).

| Step | Action | Notes |
| ---- | ------ | ----- |
| **2.1** | Create nextGPU-steam | Skip if already done in 1.2. |
| **2.2** | Grant Steam library ACL | Denies NextGPUSteam write on `libraryfolders.vdf` and create on `steamapps\common`. Leaves existing game-folder permissions. Does not deny disks. |
| **2.2b** | Deny nextGPU on game disks | Fast drive-root deny for `NextGPURestricted`. Skips `C:` and renter storage `U:`. |
| **2.2c** | Apply Playnite ACL | NextGPUSteam Modify on the Playnite folder. NextGPURestricted denied Write/Delete. Users permissions stay unchanged. |
| **2.3** | Update ACL for new games | Ops re-apply of the NextGPUSteam new-library / new-game denies. |
| **2.4** | Start Steam as nextGPU-steam | Smoke: Steam UI without Admin. |
| **2.5** | Show session AppID | Reads `%ProgramData%\nextGPU\session-appid.txt`. |
| **2.6** | Clear session AppID | Unbind gate between rentals. |
| **2.7b** | Register SteamService IFEO | Path-filtered IFEO for `Steam\bin\SteamService.exe` so `nextGPU-steam` does not hit a UAC deny. Steam Client Service runs the installscript. |
| **2.8** | Register IFEO from allowlist | HKLM Debugger for **non-Steam** `@ADMIN` game EXEs only. Steam skipped (early Ensure). Clears stale Steam IFEO keys. |
| **2.8b** | Show IFEO + allowlist status | Non-Steam `@ADMIN` candidates vs registered Debugger keys. |
| **2.8c** | Clear all NextGPU IFEO | Remove NextGPU.Launcher Debugger entries, SteamService filter, and Admin helper filters (anti-cheat exception / recovery). |

**Done when:** Steam updates/plays as steam user; Steam Client Service runs installscript; renter cannot write library; non-Steam `@ADMIN` IFEO only when needed (per-title AC test).
<!-- /SECTION:steam -->

<!-- SECTION:appcontrol -->
## 3. App control

Goal: AppLocker + CLM for **nextGPU** only. **Requires Windows Enterprise / Education / Server** (not Home/Pro without AppLocker module).

| Step | Action | Notes |
| ---- | ------ | ----- |
| **3.1** | Enable AppID services | Application Identity for AppLocker. |
| **3.2** | AppLocker paths (Audit) | Deny execute from Downloads/Desktop/Temp for `nextGPU`. |
| **3.3** | LOLBin deny (Audit) | mshta/rundll32/… for `nextGPU` only. |
| **3.4** | Shell deny (Audit) | cmd/powershell/regedit/taskmgr — Deny `nextGPU` + exclude **NextGPU-Admin** shells. **Allow=* for Administrators**. |
| **3.5** | PowerShell CLM for nextGPU | Constrained Language for renter hive only. |
| **3.6** | AppLocker paths (Enforce) | Only after Audit looks clean. |
| **3.7** | Shell deny (Enforce) | Confirm an admin **other than NextGPU-Admin** can still open powershell. |

**Emergency:** Clear AppLocker → or WinRE delete `HKLM\SOFTWARE\Policies\Microsoft\Windows\SrpV2`.

**Model**

- Allow = `BUILTIN\Administrators`
- Deny = exact `nextGPU`
- NextGPU-Admin: no interactive logon + shell Deny (games still elevate via Service)

**Home SKU:** skip this tab on Windows Home — module `Set-AppLockerPolicy` is missing. Use Enterprise gold images for rental hosts.
<!-- /SECTION:appcontrol -->

<!-- SECTION:verify -->
## 4. Verify

Goal: do not admit a rental until verify **Pass**.

| Step | Action | Notes |
| ---- | ------ | ----- |
| **4.1** | Run pre-session verify | Fail ⇒ do not open the session. |
| **4.2** | Refresh verify baseline | After a known-good Steam update. |
| **4.3** | Queue EndSession recreate | Recreate `nextGPU`, `nextGPU-steam`, `NextGPU-Admin` at next boot recovery. |

Open the verify log if 4.1 fails. Fix Host/Steam/App control, then re-run 4.1 until Pass.
<!-- /SECTION:verify -->

---

## Quick identity map

| Account | Role | Interactive RDP | Notes |
| ------- | ---- | --------------- | ----- |
| **nextGPU** | Renter | Yes | Restricted group; AppLocker/CLM target |
| **nextGPU-steam** | Steam UI / update | Prefer no desktop | NextGPUSteam group; not in NextGPURestricted |
| **NextGPU-Admin** | Service elevate | Allowed; **hidden** after 1.11 | Interactive stays for CreateProcessWithLogonW; AppLocker may still Deny shells |
| **Administrators** (e.g. Authority) | Ops setup | Yes | AppLocker Allow=* |

## Related docs

- [SECURITY-HARDENING-DECISIONS.md](SECURITY-HARDENING-DECISIONS.md) — locked decisions
- [PRIV-ESC-CHECKLIST.md](PRIV-ESC-CHECKLIST.md) — priv-esc backlog
- [APP-CONTROL-RENTAL.md](APP-CONTROL-RENTAL.md) — App Control detail
