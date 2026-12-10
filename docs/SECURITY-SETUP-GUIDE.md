# Security setup guide (NextGPU rental host)

| Field | Value |
| ----- | ----- |
| **Audience** | Ops / host setup |
| **UI** | NextGPU App → **Security** page |
| **Decisions** | [SECURITY-HARDENING-DECISIONS.md](SECURITY-HARDENING-DECISIONS.md) |

Apply tabs **in order**: **1 Host → 2 Steam → 3 App control → 4 Verify**.  
Run elevated as an **Administrators** member (e.g. renamed **NextGPU-Authority**). Do **not** use **NextGPU-Admin** for interactive setup.

<!-- SECTION:status -->
## Status (overview)

Use this tab after other steps — it does not harden the host by itself.

1. Run **Refresh status** (pre-session checks → `last-result.json`).
2. Click **Update chips** — Sunshine / UAC / Verify should move toward **Pass**.
3. Open security logs if a step failed.

### Backup (RDP-only break-glass)

If the host is reachable **only via RDP**, arm Backup **before** applying harden:

| Action | Effect |
| ------ | ------ |
| **Backup — arm always-on security rollback** | Registers `nextGPU-SecurityRollbackBoot` as **NT AUTHORITY\SYSTEM** (SID S-1-5-18). Deploys `%ProgramData%\nextGPU\security-rollback\`. **Always runs while armed:** AtStartup+5 min, **and every 30 min**, Enabled, StartWhenAvailable, restart-on-failure (5×1 min). Not Admin / not any RDP user. |
| **Backup — status / unregister** | Confirm Enabled + SYSTEM principal; remove when harden is stable. |
| **Backup — run rollback now (as SYSTEM)** | Re-enable if Disabled, then `Start-ScheduledTask` (SYSTEM, not your RDP token). |

Rollback covers **Security tabs 1–4**:

| Tab | Rolled back |
| --- | ----------- |
| **1 Host** | RDP on; clear deny-interactive/RDP; restore Sunshine/NextGPU/ProgramData path inheritance; UAC user prompt → 3 |
| **2 Steam** | `session-appid` → off; remove nextGPU / nextGPU-steam / NextGPU-Admin ACEs on libraries + profiles |
| **3 App control** | AppLocker NotConfigured + remove SrpV2; disable nextGPU CLM; clear IFEO Debuggers pointing at NextGPU.Launcher |
| **4 Verify** | Delete `endsession-reset-pending.flag`; delete `verify\last-result.json` |

**Not** undone (on purpose): local accounts, NextGPUService install, Sunshine/Admin **password rotates**, `verify\baseline.json`. Machine-wide — independent of who is logged on.

**Warning:** While armed, rollback **keeps re-applying** (boot + interval). You cannot keep harden sticky until you **Unregister**.

**Pass criteria before admitting a renter**

- Sunshine chip **Pass** (Web UI secret present under ProgramData).
- UAC chip **Pass** (`ConsentPromptBehaviorUser = 0`).
- Verify chip **Pass** (pre-session verify OK).
- Boot rollback task **unregistered** (or you intentionally keep it for soak testing).

Related: Status tab actions only. Full gate is **4. Verify**.
<!-- /SECTION:status -->

<!-- SECTION:host -->
## 1. Host (P0)

Goal: accounts, NextGPUService, Sunshine/path locks, UAC, secrets.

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

### 1C — Sunshine & paths

| Step | Action | Notes |
| ---- | ------ | ----- |
| **1.5** | Lock Sunshine (ACL) | Admin+SYSTEM on Sunshine config/install. |
| **1.6** | Rotate Sunshine Web UI password | Unique per-host Web UI secret (confirm prompt). |
| **1.7** | Lock service paths | Users get RX on NextGPU/Sunshine folders — not Modify. |
| **1.8** | Apply rental UAC policy | Renter cannot drive Admin UAC. |
| **1.9** | Rotate per-host Admin secret | Optional rotate of NextGPU-Admin password. |
| **1.10** | Check secret locations | Must fail if secrets sit under user-writable folders. |
| **1.11** | Deny interactive/RDP for NextGPU-Admin | `-Apply`: console+RDP deny for elevate account only. Requires **NextGPU-Authority** (or another admin). Arm Backup first on RDP-only hosts. |
| **1.11b** | Clear interactive/RDP deny | Recovery / unlock if locked out. |
| **1.11c** | Show interactive/RDP rights status | Inspect deny/allow lines. |

**Done when:** Service running, Sunshine+UAC chips Pass (or near), secret check OK; NextGPU-Admin cannot interactive/RDP (Authority can).
<!-- /SECTION:host -->

<!-- SECTION:steam -->
## 2. Steam & session

Goal: Steam runs as **nextGPU-steam**; renter has no useful library rights. NextGPU-Admin interactive/RDP deny is Host **1.11** (Apply after Authority exists; Clear = recovery).

| Step | Action | Notes |
| ---- | ------ | ----- |
| **2.1** | Create nextGPU-steam | Skip if already done in 1.2. |
| **2.2** | Grant Steam library ACL | Modify for steam user; deny write for `nextGPU`; deny new folders on `common`. ACL on large libraries can take a long time. |
| **2.3** | Isolate profiles | Cross-profile deny between `nextGPU` and `nextGPU-steam`. |
| **2.4** | Start Steam as nextGPU-steam | Smoke: Steam UI without Admin. |
| **2.5** | Show session AppID | Reads `%ProgramData%\nextGPU\session-appid.txt`. |
| **2.6** | Clear session AppID | Unbind gate between rentals. |
| **2.7** | Ensure Steam game prereqs | Pipe `ensure-game-prereqs` for AppID/install dir — Admin InstallScript `Run Process` + protected `Copy Files`, set `HasRunKey` / `HasRunString*`. Skip Firewall. Then Steam Play as `nextGPU-steam`. |
| **2.8** | Register IFEO from allowlist | HKLM Debugger for **non-Steam** `@ADMIN` game EXEs only. Steam skipped (early Ensure). Clears stale Steam IFEO keys. |
| **2.8b** | Show IFEO + allowlist status | Non-Steam `@ADMIN` candidates vs registered Debugger keys. |
| **2.8c** | Clear all NextGPU IFEO | Remove NextGPU.Launcher Debugger entries (anti-cheat exception / recovery). |

**Done when:** Steam updates/plays as steam user; Sunshine/Playnite Ensure Admin prereqs before `-applaunch`; renter cannot write library; non-Steam `@ADMIN` IFEO only when needed (per-title AC test).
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
| **nextGPU-steam** | Steam UI / update | Prefer no desktop | Library Modify; not in NextGPURestricted |
| **NextGPU-Admin** | Service elevate | **No** after 1.11 Apply | Deny interactive+RDP; AppLocker may still Deny shells |
| **Administrators** (e.g. Authority) | Ops setup | Yes | AppLocker Allow=* |

## Related docs

- [SECURITY-HARDENING-DECISIONS.md](SECURITY-HARDENING-DECISIONS.md) — locked decisions
- [PRIV-ESC-CHECKLIST.md](PRIV-ESC-CHECKLIST.md) — priv-esc backlog
- [APP-CONTROL-RENTAL.md](APP-CONTROL-RENTAL.md) — App Control detail
