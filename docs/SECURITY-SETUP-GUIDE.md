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

**Pass criteria before admitting a renter**

- Sunshine chip **Pass** (Web UI secret present under ProgramData).
- UAC chip **Pass** (`ConsentPromptBehaviorUser = 0`).
- Verify chip **Pass** (pre-session verify OK).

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

**Done when:** Service running, Sunshine+UAC chips Pass (or near), secret check OK.
<!-- /SECTION:host -->

<!-- SECTION:steam -->
## 2. Steam & session

Goal: Steam runs as **nextGPU-steam**; renter has no useful library rights; Admin has no interactive logon.

| Step | Action | Notes |
| ---- | ------ | ----- |
| **2.1** | Create nextGPU-steam | Skip if already done in 1.2. |
| **2.2** | Grant Steam library ACL | Modify for steam user; deny write for `nextGPU`; deny new folders on `common`. ACL on large libraries can take a long time. |
| **2.3** | Isolate profiles | Cross-profile deny between `nextGPU` and `nextGPU-steam`. |
| **2.4** | Deny interactive Admin logon | **NextGPU-Admin only.** Authority / other Administrators keep RDP. |
| **2.5** | Start Steam as nextGPU-steam | Smoke: Steam UI without Admin. |
| **2.6** | Show session AppID | Reads `%ProgramData%\nextGPU\session-appid.txt`. |
| **2.7** | Clear session AppID | Unbind gate between rentals. |

**Done when:** Steam updates/plays as steam user; renter cannot write library; Admin cannot RDP/console.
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
| **NextGPU-Admin** | Service elevate only | **No** | Shell Deny in AppLocker |
| **Administrators** (e.g. Authority) | Ops setup | Yes | AppLocker Allow=* |

## Related docs

- [SECURITY-HARDENING-DECISIONS.md](SECURITY-HARDENING-DECISIONS.md) — locked decisions
- [PRIV-ESC-CHECKLIST.md](PRIV-ESC-CHECKLIST.md) — priv-esc backlog
- [APP-CONTROL-RENTAL.md](APP-CONTROL-RENTAL.md) — App Control detail
