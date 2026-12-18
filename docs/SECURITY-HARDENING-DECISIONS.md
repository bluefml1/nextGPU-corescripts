# Security hardening — decisions (nextGPU rental hosts)

| Field | Value |
| ----- | ----- |
| **Audience** | Engineering / ops |
| **Status** | Decided direction (implement in phases); Steam elevation model **revised 2026-11-27** |
| **Date** | 2026-11-27 |
| **Related** | [SECURITY-SETUP-GUIDE.md](SECURITY-SETUP-GUIDE.md) (ops steps / Security UI), [SECURITY-AUDIT.md](SECURITY-AUDIT.md), [APP-CONTROL-RENTAL.md](APP-CONTROL-RENTAL.md), `scripts/runtime/Steam-LibraryAcl.ps1`, pipe `NextGPUControl` / `NextGPU.Launcher --play-elevated` |

This document records **what we discussed and locked in**. Prefer this over older notes when they conflict (including older “Steam always NextGPU-Admin” wording in [APP-CONTROL-RENTAL.md](APP-CONTROL-RENTAL.md)).

---

## 1. Goals

- Renter account **`nextGPU`** must not get arbitrary Admin / SYSTEM and must be **locked out of Steam/library control** (ACL deny / no useful rights on those trees).
- Games are **preinstalled**; users must **not** install new Steam titles on the machine.
- Per rental session: only the **selected AppID** may be launched via NextGPU (pipe + session ACL).
- Prefer **auto / fleet-friendly** controls (~100 hosts). No per-update ops (no hash-per-game). Prefer **no host reboot during rental**; WDAC/MI first enablement belongs on the **gold image** (one-time reboot OK).
- **Reduce Admin blast radius:** Steam UI / CEF must **not** run as NextGPU-Admin. Games that need Admin are elevated **only** via NextGPU Service.
- **NextGPU-Admin** is the Service elevate identity. **Hide** NextGPU-Admin / nextGPU-steam / NextGPU-Authority on the lock screen (`SpecialAccounts\UserList`). **Do not** deny interactive or RDP for NextGPU-Admin — `CreateProcessWithLogonW` needs interactive logon. Ops interactive setup = **NextGPU-Authority**. AppLocker may still exclude NextGPU-Admin from ops shells. Break-glass: `Set-NextGpuDenyInteractiveLogon.ps1 -Clear` and/or `Clear-NextGpuAppControl.ps1` (full Security rollback task was removed).
- Renter pressing **Play in Steam UI** remains a normal action (Steam as `nextGPU-steam`). Early Service `ensure-game-prereqs` only **validates the allowlisted install folder** and Steam Client Service readiness. **Steam Client Service** runs `installscript.vdf` (redists / publisher installers). IFEO remains for **non-Steam** `@ADMIN` titles only.
- **No rental session opens until pre-session verify passes** (host/script gate before the renter is admitted).

---

## 2. Decision summary (locked)

| Topic | Decision |
| ----- | -------- |
| **Steam flow (LOCKED)** | Create a **dedicated non-admin** local user (name: `nextGPU-steam`). **NextGPU Service** starts/runs **Steam as that user** (token into the interactive session — not Session 0). **ACL is granted to `nextGPU-steam`** for Steam client + approved library dirs. Account **`nextGPU` (renter) is fully restricted** on those paths — no write, no install/update control; treat as deny / no effective rights beyond whatever minimal RX is required to not break the streamed desktop (prefer **no** library rights for `nextGPU` at all). |
| **Why this Steam user exists** | **So Steam can Update without Admin.** Self-update only works if the Steam process identity has **Write/Modify** on the library. Granting that to `nextGPU` would let the renter rewrite games — rejected. Granting Admin to Steam for update — rejected (Admin blast radius). Therefore Write ACL goes **only** to `nextGPU-steam`, and Service runs Steam as that user. |
| **Steam process identity** | Steam = **`nextGPU-steam` only** (non-admin). Steam is **never** NextGPU-Admin. Sunshine `launchGame.ps1` / Service launch-as-steam-user use that identity. |
| **Game elevation** | Game binaries that need Admin are started by **NextGPU Service** (`launch-elevated` / allowlist `RunAsAdmin`). Steam stays medium integrity under `nextGPU-steam`. |
| **Steam Play + installscript** | Early **`ensure-game-prereqs`** confirms allowlisted install dir + Steam Client Service ready, then `launch-as-steam-user` / normal `Game.exe`. **Steam Client Service** runs installscript. **No Steam game IFEO.** Path-filtered IFEO on `Steam\bin\SteamService.exe` (Security **2.7b**) keeps nextGPU-steam off a UAC deny. |
| **Non-Steam → Admin game** | **IFEO (HKLM)** on the game EXE → `NextGPU.Launcher` → pipe → Service elevates (Security **2.8**). |
| **Steam Launch Options / `%command%` wrap** | **Rejected as security boundary** — editable by the Steam process user; not enforcement. |
| Steam / library ACL | **Current scripts:** principal = local group **`NextGPUSteam`** (member `nextGPU-steam`; SID survives account recreate). `Grant-SteamLibrarySteamUserAcl.ps1` **denies** create on `steamapps\common` and write on `libraryfolders.vdf`; leaves existing game-folder ACLs. Disk deny for renter = separate `Set-NextGpuRenterDiskDeny.ps1` (**NextGPURestricted**). Playnite ACL = `Apply-PlayniteSteamUserAcl.ps1`. **Removed:** `Grant-SteamLibraryAdminAcl.ps1` / Bypass Admin Steam ACL buttons. |
| **`nextGPU-steam` ↔ other users’ folders** | **LOCKED — block.** `nextGPU-steam` must **not** read/write/list other users’ profile trees (`C:\Users\nextGPU\…`, other local profiles, their Desktop/Downloads/Documents/AppData, etc.). Enforce with **NTFS ACL deny / remove Users-group grants** on those profiles — **not** by relying on the other account having a password. Empty / no password on `nextGPU` (or any peer user) must **not** imply cross-profile access for `nextGPU-steam`. Symmetrically keep `nextGPU` out of `nextGPU-steam`’s profile except where an explicit, documented exception is required. |
| New Steam installs | **Blocked by ACL** — deny create on `steamapps\common`; Full/Modify only on existing game dirs |
| User installs new games via Steam UI | **Out of policy** — preinstall + update only |
| “Games off system drive ⇒ update without Admin” | **Partially true** — update needs **Write ACL for the Steam user**, not UAC. Data-drive install alone does **not** grant write if ACL still denies Users. |
| Pipe elevate (F-01–F-03) | **Done** — no free `Exe` for non-admin; ignore Args/WorkingDir for renters; allowlist / `elevated-helpers.json` |
| How Launcher calls Service | **Named pipe** `\\.\pipe\NextGPUControl`, JSON `op: launch-elevated` + exe/args/cwd → Service allowlist → spawn as NextGPU-Admin (`PlayElevatedClient` / `NextGPU-PlayElevated.ps1`) |
| Session launch scope | **Do next** — Service allows only the **chosen AppID** (exact launch spec) for that session |
| **Verify before enter session** | **LOCKED.** Before a rental session is opened (before renter is admitted / before Steam+game for that hire), run a **pre-session verify script** (Service/ops). **Fail ⇒ do not enter session.** Scope: integrity of approved game/Steam trees vs expected baseline (and related host checks as implemented — ACL principals, secrets location, users provisioned). This is an **ops/session gate**, **not** WDAC hash-allow per patch (still rejected as App Control primary). After a successful Steam Update in-session, baseline may be refreshed by a controlled path so the next session verify stays valid. |
| **EndSession user/profile hygiene** | **LOCKED.** On EndSession: wipe Steam profile/userdata as needed; **recreate** session principals **`nextGPU`**, **`nextGPU-steam`**, and **NextGPU-Admin** (fresh identities for the next hire). Reduces cross-rental persistence in profiles. |
| **Workshop / third-party mods** | **LOCKED — out of policy** on NextGPU Steam titles. No mod/Workshop content path as a supported attack surface. |
| **Secrets location** | **LOCKED.** Host secrets/keys must **not** live in shared/renter-readable folders; keep under **Admin/SYSTEM-only** paths (and verify before session may check this). |
| **Residual attack risk (when stack works)** | **LOCKED.** Under §7.1, classic “renter plants malware into the game library” is **out**. **Primary in-design residual is RCE / in-process** (Steam, elevated games, Service/pipe). **Separately**, priv-esc rows A9/A12/A10/C2/A6 etc. remain until §7.5 P0–P2 are done — do not read “RCE-only” as “checklist complete”. Renter breaking their own session as `nextGPU` is **accepted**. |
| Wrong game while Steam open | **Session ACL** narrow Write/Full to that AppID’s dir; **no process watchdog** (rejected — lag / UX). Rely on ACL + pipe AppID bind. |
| AppLocker | After session AppID — for **`nextGPU` only**: deny **running** EXE/script from user-writable paths (Downloads/Desktop/Temp, …). **Still allow download/save** to those user paths (write OK; execute not). Do not block Steam (`nextGPU-steam`) or Service-elevated games |
| WDAC | After AppLocker path is audited — publisher + FilePath on ACL-protected trees; **UMCI Audit → Enforce** |
| Hash rules for games / “SteamVerify then hash-allow” | **Rejected** as primary — every Steam patch changes hashes; fleet ops + policy refresh/reboot pressure; Verify ≠ WDAC rules |
| `ISteamApps/UpToDateCheck` + Admin steamcmd helper | **Not primary** — valid detect signal, but `app_update` needs **login as an account that owns the game**; puts fleet Steam credentials on hosts. Prefer Steam non-admin **self-update** with Write ACL instead. |
| Managed Installer on `Steam.exe` | **Rejected** — would trust everything Steam writes |
| Managed Installer on each Steam game EXE | **Rejected** — Steam (not the game EXE) writes updates |
| **Managed Installer — first App Control step** | **Yes, non-Steam only** — Garena, HoYoPlay, LevelUp, Epic (installer/updater EXEs only). Steam stays ACL + later path/publisher |
| WDAC Option 13 | **Enable when MI is turned on** for non-Steam launchers + `appidsvc` + `AppLockerFltr`. Not used to trust Steam |
| **Lock screen / NextGPU-Admin logon** | **LOCKED (current Apply).** `Set-NextGpuDenyInteractiveLogon.ps1 -Apply` **hides** NextGPU-Admin, nextGPU-steam, and NextGPU-Authority on the sign-in screen (`SpecialAccounts\UserList=0`). For **NextGPU-Admin**, **remove** interactive/RDP deny so Service `CreateProcessWithLogonW` and RDP as Admin still work. Require another Administrators member (e.g. **NextGPU-Authority**) for Apply safeguards. Clear (`-Clear`) = break-glass unhide / restore. Renter `nextGPU` interactive OK. |
| Shell deny (cmd / PowerShell) | **LOCKED — Phase 4, with AppLocker.** **Allow=*** for **BUILTIN\Administrators** (all admin accounts, including renamed Authority). **Deny** shells for exact **`nextGPU`**. **Exclude NextGPU-Admin** from ops shells (Deny shell tools for that exact user — Deny beats Administrators Allow; Service-elevated **games** still allowed). Script collection **NotConfigured**. Audit→Enforce. Clear via `Clear-NextGpuAppControl.ps1` / WinRE. |
| **LOLBin restrictions (A1)** | **LOCKED — P1 (with AppLocker 2b), after P0.** For group/`nextGPU` only: AppLocker (and later WDAC) **deny or tightly restrict** common LOLBins used to run payload without a custom exe (e.g. `mshta`, `rundll32`, `regsvr32`, `certutil`, `bitsadmin`, `wscript`/`cscript`, `msbuild` — exact list tuned on gold image Audit). Do **not** delete System32 binaries. Do **not** apply these denies to SYSTEM / NextGPU-Admin / `nextGPU-steam` unless a title breaks and is exception-listed. Complements path execute-deny (Downloads/Desktop/Temp); does **not** replace P0 (Sunshine/service ACL/UAC/LAPS) or Steam ACL. |
| **PowerShell CLM (A1)** | **LOCKED — P1.** Enable **Constrained Language Mode for `nextGPU` only** (renter). **Admin / SYSTEM / ops automation keep Full Language.** Reduces PS cradles/.NET abuse in the rental session. Pair with AppLocker script rules where needed. Not a substitute for pipe/Steam hardening. |
| **Priv-esc backlog (A1–A12)** | This doc’s Steam/session stack is **not** a full A1–A12 checklist. Coverage + **P0/P1/P2** priorities are locked in **§7.4–7.5**. P0 (do next alongside Steam split): Sunshine harden, service-folder ACL (A12), UAC user elevate off, per-host Admin password/LAPS (C2), keep pipe/IFEO tight (A8). P1 includes AppLocker path execute-deny + **LOLBin + CLM** for `nextGPU`. |
| Cloudflare / secrets (F-04+) | **Separate track** — SECURITY-AUDIT; overlaps A7/A9/C2 |

---

## 3. Architecture (agreed layers)

```text
┌─────────────────────────────────────────────────────────────┐
│ A. Disk ACL (LOCKED principals)                             │
│    nextGPU (renter): RESTRICT — no useful rights on Steam   │
│      client / steamapps library (deny write; prefer deny    │
│      all on those trees except unavoidable OS defaults)     │
│    nextGPU-steam (non-admin): Modify on ApprovedDirs +      │
│      Steam client/userdata as needed for Play/Update        │
│    Isolate profiles: nextGPU-steam DENIED on C:\Users\      │
│      <other>\ (incl. nextGPU) — password or not irrelevant  │
│    common → DENY create new game dirs (AD/WD) for           │
│      NextGPUSteam group; deny write on libraryfolders.vdf   │
│    Disk deny: NextGPURestricted on non-system game drives   │
│    NextGPU-Admin: elevate via Service; hidden on lock       │
│      screen; interactive logon stays allowed for handoff    │
└───────────────────────────┬─────────────────────────────────┘
                            ▼
┌─────────────────────────────────────────────────────────────┐
│ B. Steam client (LOCKED flow)                               │
│    1. Create local user nextGPU-steam (non-admin)           │
│    2. Set ACL for nextGPU-steam on Steam + libraries        │
│    3. Restrict nextGPU hard on those paths                  │
│    4. NextGPU Service launches Steam AS nextGPU-steam       │
│       into the interactive session (CreateProcessAsUser /   │
│       equivalent) — Steam never runs as nextGPU or Admin    │
│    Play + Update use nextGPU-steam Write, not elevation     │
└───────────────────────────┬─────────────────────────────────┘
                            ▼
┌─────────────────────────────────────────────────────────────┐
│ C. Elevate path (Admin games only)                          │
│    Steam Play → CreateProcess(Game.exe) as nextGPU-steam    │
│    IFEO (HKLM) → NextGPU.Launcher (nextGPU-steam)           │
│    Launcher → pipe NextGPUControl → launch-elevated         │
│    Service → Game.exe as NextGPU-Admin                      │
│    IFEO does NOT elevate; Service does                      │
└───────────────────────────┬─────────────────────────────────┘
                            ▼
┌─────────────────────────────────────────────────────────────┐
│ D. NextGPU Service / pipe (PARTIAL — extend)                │
│    F-01–F-03: allowlist / helpers                           │
│    Owns starting Steam as nextGPU-steam                     │
│    NEW: session binds one AppID (game exe spec)              │
│    NEW: clear binding on EndSession                         │
└───────────────────────────┬─────────────────────────────────┘
                            ▼
┌─────────────────────────────────────────────────────────────┐
│ E. Session guard (TO BUILD)                                 │
│    BEFORE admit renter: pre-session VERIFY must pass        │
│    On session start: ACL Write/Full only that AppID’s dir   │
│      for nextGPU-steam (not for nextGPU)                    │
│    NO process watchdog (lag)                                │
│    EndSession: clear AppID; recreate users; keep NextGPUSteam denies │
└───────────────────────────┬─────────────────────────────────┘
                            ▼
┌─────────────────────────────────────────────────────────────┐
│ F. AppLocker → then WDAC                                    │
│    AppLocker (nextGPU): deny EXECUTE from user paths        │
│      Downloads/Desktop/Temp — download/write still allowed  │
│    + LOLBin deny/restrict for nextGPU (P1, Audit→Enforce)   │
│    + PowerShell CLM for nextGPU only (Admin/SYSTEM Full)    │
│    MI non-Steam first + WDAC Option 13 (gold image)         │
│    WDAC later: publisher + protected FilePath; UMCI         │
│    No hash-primary for games; no MI-Steam / MI-per-game     │
└─────────────────────────────────────────────────────────────┘
```

**NextGPU Service** starts Steam as `nextGPU-steam` and authenticates what may be **elevated** via the pipe.  
**`nextGPU`** is the streamed renter identity — **not** the Steam process owner and **not** a library writer.  
**AppLocker** does **not** stop the renter from **downloading/saving** under their profile paths; it only limits **execution** from those locations (phase 2b).  
**LOLBin rules** stop “run payload via signed Windows helpers”; **CLM** limits PowerShell power for the renter only.  
**WDAC/AppLocker** decide what binaries may **run on the OS**.  
**IFEO** only **redirects** `Game.exe` start to the Launcher; it is not an elevation mechanism.

---

## 4. Steam model (explicit)

### 4.0 Locked flow (canonical)

```text
Provision host
  → create nextGPU-steam (local, non-admin) + NextGPUSteam group membership
  → ACL: NextGPUSteam deny new library / new game folder (Security 2.2 / 2.3)
  → ACL: NextGPURestricted disk deny on game drives (Security 2.2b)
  → ACL: Playnite folder NextGPUSteam Modify + NextGPURestricted deny Write/Delete (2.2c)
  → ACL: block nextGPU-steam from other users’ folders (profile isolation hooks)
       — enforced by ACL, independent of whether those users have a password

Session / Play
  → NextGPU Service / launchGame starts steam.exe as nextGPU-steam (interactive session)
  → User on nextGPU desktop sees/streams; Steam process token = nextGPU-steam
  → Update/Play in Steam UI write as nextGPU-steam (existing folder ACLs)
  → Steam Client Service runs installscript when Steam requests it (2.7b IFEO helper)
  → Non-Steam Admin games: IFEO → Launcher → Service → NextGPU-Admin (2.8)
```

**Locked:** Service / Sunshine is responsible for running Steam **through** `nextGPU-steam`. Do **not** run Steam as `nextGPU`. Do **not** run Steam as NextGPU-Admin.

### 4.1 Identities

| Process / account | Identity | Why |
| ----------------- | -------- | --- |
| `steam.exe` / Steamwebhelper | **`nextGPU-steam` only** (non-admin) | Update + UI without Admin; CEF ≠ Admin; renter cannot own the process |
| `Game.exe` (when `@ADMIN` / policy says so) | NextGPU-Admin via Service | Titles that truly need elevation |
| Other games | `nextGPU-steam` if no Admin required | Least privilege |
| Streamed desktop user | **`nextGPU`** | Renter surface — ACL restricted off Steam/library; **interactive logon OK** |
| **NextGPU-Admin** | Service elevate only | **Hidden** on lock screen (1.11); interactive/RDP **allowed** for CreateProcessWithLogonW; may be excluded from ops shells |
| **Other Administrators** (e.g. **NextGPU-Authority** = renamed built-in admin) | RDP / Controller setup | **Interactive logon OK** (also hidden on lock screen after 1.11) |

**Why this replaced “Steam always Admin” (and why not Steam-as-`nextGPU`):**  
Steam **only updates if its process can write the library**. That Write must **not** sit on `nextGPU` (renter could plant/replace files) and should **not** require NextGPU-Admin for the whole Steam UI. So Write ACL is granted **only** to **`nextGPU-steam`**, and Service runs Steam as that user — **that is what makes Update work** while keeping the renter locked out.

**Session note:** Steam must not run in Session 0. Service uses the active interactive session and the `nextGPU-steam` token (`CreateProcessAsUser` / equivalent). Profile/overlay/AC must be validated with this split (Steam user ≠ streamed `nextGPU` logon).

### 4.2 Current shipping path

- Sunshine `launchGame.ps1` starts **`steam.exe -applaunch` as `nextGPU-steam`** (not NextGPU-Admin).
- Security **2.2 / 2.2b / 2.2c / 2.7b / 2.8** implement the ACL + SteamService helper IFEO + non-Steam `@ADMIN` IFEO path.
- Preferred Service CreateProcessAsUser with `nextGPU-steam` token into the interactive session remains the canonical model in §4.0.

### 4.3 What ACL prevents / allows

| Action | `nextGPU` (renter) | `nextGPU-steam` / **NextGPUSteam** | NextGPU-Admin |
| ------ | ------------------ | ---------------------------------- | ------------- |
| Interactive logon (console / RDP / stream desktop) | **Yes** (renter) | Prefer no standalone desktop; hidden on lock screen after 1.11 | **Allowed** but **hidden** on lock screen (Service handoff) |
| Useful rights on Steam client / library | Restricted via disk deny / group policy as applied | Existing Modify on installed games (host layout); **deny** new library / new `common` folder | Elevate games via Service; no Admin Steam ACL grant script |
| Access other user’s profile (`C:\Users\<other>\…`) | Own profile only | **No** (ACL deny — password on peer irrelevant) | Ops/SYSTEM only as needed |
| Create new folder under `steamapps\common` | No | **No** (DENY AD/WD on `common` for NextGPUSteam) | N/A (not via Admin ACL script) |
| Update files inside an approved game dir | **No** (disk deny / no write) | **Yes** when existing ACLs allow Modify | Via elevated game process when needed |
| Install a brand-new title into `common` | **No** | **No** | **No** |

Code: `scripts/runtime/Steam-LibraryAcl.ps1` + `Grant-SteamLibrarySteamUserAcl.ps1` + `Set-NextGpuRenterDiskDeny.ps1`.  
Also harden **profile ACLs** so `nextGPU-steam` cannot traverse other users’ folders (do not rely on “user has a password”).

### 4.4 Early Steam readiness + IFEO (non-Steam only)

**Steam (locked):** know AppID/install dir from `launchGame.ps1` or Playnite → Service `ensure-game-prereqs` (allowlisted folder + Steam Client Service ready) → Steam `-applaunch` as `nextGPU-steam` → Steam Client Service runs installscript → normal `Game.exe`. Status: `%ProgramData%\nextGPU\prereq-status.json`.

**Non-Steam @ADMIN IFEO (enforcement)**

```text
Epic/Desktop @ADMIN CreateProcess(Game.exe)
  → IFEO Debugger (HKLM) runs NextGPU.Launcher --play-elevated
  → Launcher connects \\.\pipe\NextGPUControl
  → JSON { op: "launch-elevated", exe, args, workingDir }
  → Service allowlist / RunAsAdmin → Game.exe as NextGPU-Admin
```

- **IFEO ≈ redirect**, not “block and hand to Service.” Service never receives the IFEO callback directly.
- Service/SYSTEM spawn of the real game must **avoid IFEO recursion**.
- **Anti-cheat:** IFEO “Debugger” is often detected — **per-title test**; clear IFEO for titles that break (Security **2.8c**).
- **Steam titles:** do **not** register game-EXE IFEO; use early ensure + Steam Client Service installscript instead.

### 4.5 Rejected / weak alternatives (discussed)

| Idea | Verdict |
| ---- | ------- |
| Run Steam as `nextGPU` (renter) | **Rejected** — renter would own Steam + need library write |
| Lock-screen hide + keep Admin interactive for Service | **LOCKED** — `Set-NextGpuDenyInteractiveLogon.ps1 -Apply` (safeguards); `-Clear` = unhide / recovery |
| Elevate via Steam Launch Options + `%command%` | Editable — **not** enforcement |
| Wrapper replacing `Game.exe` on disk | Steam update overwrites; weak with Write ACL |
| Steam non-admin **without** Write for that user | **Cannot** self-update — rejected as UX |
| Admin steamcmd/`UpToDateCheck` auto-update fleet | Needs **owner account** login; secret blast radius — not default |
| Hash-allow after SteamVerify each update | Ops/reboot — **rejected** |
| MI on Steam or per game EXE | **Rejected** (see §5) |

### 4.6 Verify (pre-session gate vs Steam client “Verify integrity”)

| Kind | Role |
| ---- | ---- |
| **Pre-session verify script (LOCKED)** | **Must pass before enter session.** Ops/Service gate on approved trees (+ related host checks). Fail ⇒ no rental admit. |
| Steam client “Verify integrity of game files” | Optional repair hygiene inside Steam; **not** the session gate and **not** WDAC hash-allow. |

- “Only play + update” = **Service-run Steam as `nextGPU-steam` + ACL + session AppID + IFEO/pipe elevate + pre-session verify gate**.
- Still **reject** turning every Steam patch into a fleet WDAC FileHash policy.

---

## 5. Managed Installer — non-Steam first

Steam updates are **not** secured by MI. First App Control step = MI only for launchers **outside** Steam:

| In scope (MI) | Out of scope (not MI) |
| ------------- | --------------------- |
| Approved launcher/updater EXEs: Garena, HoYoPlay, LevelUp, Epic | `Steam.exe` |
| Files those processes write (install/update of that stack) | Each Steam game EXE — Steam writes those updates |

Requirements when turned on:

- AppLocker marks only those approved launcher binaries as Managed Installers.
- Services: `appidsvc`, `AppLockerFltr`.
- WDAC **Enabled:Managed Installer** (option 13).
- Pair with ACL (renter cannot write those install roots).
- Prefer enable on **gold image** (accept one-time reboot); do not require reboot per rental/update.

**Secure stack with MI:** MI = trust pipe for **non-Steam updater output** only. Still need AppLocker to deny **execute** from renter user paths (download/write remains allowed), Steam ACL/session/IFEO path, secret ACL, EndSession cleanup. MI does **not** mitigate in-process RCE.

---

## 6. Session = one AppID (decided behavior)

```text
Before enter session (LOCKED gate)
  → run pre-session VERIFY script
  → if fail: do NOT admit renter / do NOT start rental Play path
  → if pass: continue

Rental / session start
  → bind allowedAppId (backend or host config)
  → pipe accepts only that AppID’s launch spec
       (target: game exe + args; interim: steam -applaunch <id>)
  → session ACL: Write/Full only that game dir under common
  → NO process watchdog

EndSession
  → clear AppID binding; NextGPUSteam denies stay on group SID
  → kill elevated Admin game processes as needed
  → wipe Steam profile/userdata; recreate nextGPU,
       nextGPU-steam, NextGPU-Admin for next hire
```

**Note:** “One path” means **one launch specification** (exe + args / AppID), not bare `Steam.exe` with any UI choice. Session ACL limits which tree is writable; IFEO+allowlist limit which game may elevate.

**Pre-session verify** catches unexpected changes under approved game/Steam paths (and other checks the script owns) **before** the next renter gets the machine. It complements ACL (renter cannot write lib) and does **not** replace in-session RCE defenses.

Playnite logon elevate / companions: **system exceptions** (not the rented game AppID), or redesign if they conflict.

---

## 7. Residual risk (LOCKED threat-model conclusion)

### 7.1 Assumptions (“stack working as designed”)

- Steam = `nextGPU-steam` (non-admin) with library Write; `nextGPU` hard-restricted off Steam/library  
- No Workshop/mods on catalog titles; Steam titles treated as preinstalled/reviewed depots  
- Pre-session verify gate; EndSession wipe Steam profile + recreate `nextGPU` / `nextGPU-steam` / NextGPU-Admin  
- Secrets only on Admin/SYSTEM paths; NextGPU-Admin / steam / Authority **hidden** on lock screen (**Apply** with Authority safeguard); Admin interactive stays allowed for Service handoff  

- Pipe F-01–F-03 held; renter reaches the host via Sunshine/Moonlight only  
- Renter may abuse **their own** session as `nextGPU` (accepted — not a “system compromise” goal)

### 7.2 What is no longer a primary attack path

| Path | Why it falls out |
| ---- | ---------------- |
| Renter copies malware into game dirs | No Write on library |
| “Steam Update delivers malware” as the main story | Official depots + verify; not the design focus |
| Mod/Workshop plant | Out of policy |
| DLL planted last session awaits next renter | Pre-session verify fails → no admit; EndSession hygiene |
| Interactive Admin on lock screen | Hidden (SpecialAccounts); logon type still allowed for Service |
| Secrets in shared folders | Moved to Admin/SYSTEM-only |

### 7.3 What remains — primarily RCE / in-process bugs

When §7.1 holds, the **main residual attack class is RCE (and equivalent in-process / Service bugs)**:

| Residual | Meaning | Notes |
| -------- | ------- | ----- |
| **RCE in Steam UI** | Code runs as `nextGPU-steam` | Library Write + live Steam session in that hire; **not** full Admin by default |
| **RCE in game** | Code runs in game process | **Worst if game is NextGPU-Admin** via IFEO/Service |
| **Bug in NextGPU Service / pipe** | Elevate/auth logic wrong | Same family as “code vuln” on the elevate door (F-01 class) — keep hardened |
| Renter session abuse as `nextGPU` | Download/run within renter rights | **Accepted** for rental UX; goal is protect **system**, not a pristine desktop |
| Edge: OS 0-day LPE, stream/auth above host | Outside Steam ACL design | Patch OS; Sunshine/Moonlight/CF in SECURITY-AUDIT |

**DLL plant by the renter** is not a working primary path under §7.1. Disk drift after a compromised `nextGPU-steam` Update window is a **verify** problem for the *next* session, not a standing “open library write for nextGPU.”

**One-line verdict (Steam/library design):** Under §7.1, classic **renter → plant library** is out; **primary in-design residual is RCE/in-process (Steam, game, Service)**. That does **not** mean A1–A12 are all done — see §7.4–7.5 for priv-esc gaps (Sunshine, service ACL, UAC, LAPS, OS misconfig).

### 7.4 Coverage vs “leo quyền” checklist (A1–A12, B, C)

Status: **Covered** = locked in this doc and sufficient when implemented; **Partial** = direction exists but mitigations incomplete; **Gap** = not decided here / must track in backlog or SECURITY-AUDIT.

| ID | Vector (short) | Status | Where / note |
| -- | -------------- | ------ | ------------ |
| **A1** | Run arbitrary code as renter (exe/LOLBin/PS) | **Partial → P1 locked** | Download allowed; AppLocker path execute-deny (2b) + **LOLBin restrict for `nextGPU`** + **PS CLM for `nextGPU` only**; Audit→Enforce; shell-deny-all still deferred |
| **A2** | Escape via high-priv UI (Open/Save→cmd) | **Partial** | Steam non-admin helps; still need minimize `@ADMIN` games + no Admin/SYSTEM UI affordances |
| **A3** | Abuse Steam/game features | **Partial** | No Workshop/mod; Launch Options not trust boundary; Non-Steam / browse-local not fully locked |
| **A4** | OS vulns (kernel/Win32k/…) | **Gap** | Edge only in §7.3 — patch/HVCI cadence elsewhere |
| **A5** | 3rd-party drivers/services | **Gap** | Not in this doc — driver blocklist / inventory |
| **A6** | Misconfig (writable services, unquoted path, …) | **Gap** | Gold-image PrivescCheck/accesschk — **P2** |
| **A7** | Leftover credentials | **Partial** | Secrets Admin/SYSTEM + no interactive Admin; AutoLogon/unattend/LAPS detail → audit / **P0 C2** |
| **A8** | Own agent (pipe/Launcher/IFEO/allowlist) | **Covered** | F-01–F-03 done; keep review/fuzz; IFEO recursion-safe on build |
| **A9** | Streaming stack (Sunshine Web UI/config) | **Partial** | **P0** — `Lock-SunshineSecurity.ps1` sets shared Web UI `bluefml1` / `letmeinpls` + folder ACL (unique per-host password not required for rental ops); Security Host Sunshine buttons were removed |
| **A10** | UAC prompt on stream | **Partial → Done on image** | **P0** — Security **1.8** `Set-NextGpuRentalUacPolicy.ps1` (EnableLUA=0 + consent prompts 0) |
| **A11** | DLL hijack / overwrite Admin game dir | **Partial** | Verify + no mod + ACL; Play-time RX binaries / update-only Write still to tighten |
| **A12** | DLL hijack / overwrite SYSTEM service dirs | **Gap** | **P0** — `Lock-NextGpuServicePaths.ps1` was removed from Security UI/repo; still need Admin+SYSTEM ACL on NextGPU/Sunshine/tool trees |
| **B1** | Persist across sessions | **Partial** | Verify + recreate users + wipe Steam profile; full disk reset optional/not required |
| **B2** | Steal next renter accounts | **Partial** | Recreate/wipe profiles; AppLocker planned |
| **C2** | Shared Admin password across fleet | **Gap** | **P0** — LAPS or unique Admin secret per host |

### 7.5 Priority backlog (LOCKED order)

Do **not** wait for “RCE-only” narrative to skip these. Recommended sequence:

| Pri | IDs | Work |
| --- | --- | ---- |
| **P0** | A8, A9, A12, A7/C2, A10 | Keep pipe/IFEO tight; harden Sunshine (unique creds, config ACL, no weak localhost admin); ACL service binaries/`ProgramData` to Admin+SYSTEM; secrets + **per-host Admin password/LAPS**; turn off normal-user UAC elevate on rental image |
| **P1** | A2, A3, A11, A1 (2b + LOLBin/CLM) | Fewer `@ADMIN` titles; Steam feature lockdown; Play = RX binaries when feasible / Write only for Update; AppLocker deny **execute** on user paths (download still OK); **LOLBin deny/restrict for `nextGPU`**; **PowerShell CLM for `nextGPU` only** (Admin/SYSTEM Full Language) |
| **P1/P2** | MI + WDAC | Phase 2a/3 as already planned (non-Steam MI first, then path/publisher UMCI) |
| **P2** | A4, A5, A6 | Patch/HVCI policy; vulnerable driver blocklist; prune tools; PrivescCheck on gold image |
| **Accept** | Renter desktop abuse as `nextGPU` | In-session mess without system rights — per §7.1 |
| **Won’t** | Hash-per-game WDAC, MI-Steam, Launch Options as enforcement, process watchdog | Unchanged |

Companion ops checklist: [`PRIV-ESC-CHECKLIST.md`](PRIV-ESC-CHECKLIST.md). This section remains the decision source when they conflict.

---

## 8. Implementation phases

| Phase | Work | State |
| ----- | ---- | ----- |
| **0** | Pipe F-01–F-03 hardening | Done in service code |
| **0** | Steam library Admin ACL grant | **Removed** — use NextGPUSteam denies + disk deny instead (`Grant-SteamLibraryAdminAcl.ps1` deleted) |
| **0b / P0** | Sunshine harden (A9); service-folder ACL Admin+SYSTEM (A12); UAC off (A10); per-host Admin secret/LAPS (C2) | **Partial** — UAC **1.8** Done; Sunshine Web UI uses shared `bluefml1` / `letmeinpls` via RegisterMachine + `Lock-SunshineSecurity.ps1`; service-path lock script removed; LAPS still ops |
| **1a** | Session AppID bind + pipe enforce | **Partial** — `SessionAppIdGate` in Service; Sunshine `launchGame.ps1` binds `session-appid.txt` per launch |
| **1a+** | **Pre-session verify** script gate — fail ⇒ do not enter session; refresh baseline after controlled updates | **Partial** — `startSession.ps1` calls `Invoke-NextGpuSunshineSecurityHooks -Phase StartSession` (verify + steam user + isolation). Verify checks users / admincred / UAC / library baseline (not the deleted secret-location script). |
| **1b** | Session ACL narrow (**no** watchdog) + EndSession restore; wipe Steam profile; **recreate** `nextGPU` / `nextGPU-steam` / NextGPU-Admin | **Partial** — `endSession.ps1` recreates rental + Admin + steam user (hooks wipe userdata / clear AppID); session ACL narrow still to tighten |
| **1c** | Create `nextGPU-steam`; NextGPUSteam denies + disk deny; profile isolation; Steam as `nextGPU-steam` | **Partial** — Security **2.2 / 2.2b / 2.2c**; `launchGame` as nextGPU-steam; Service CreateProcessAsUser-as-steam-user still preferred end-state |
| **1c+** | Hide setup accounts on lock screen; keep NextGPU-Admin interactive for Service | **Done** — `Set-NextGpuDenyInteractiveLogon.ps1 -Apply` (+ `-Clear` recovery) |
| **1d** | IFEO (HKLM) → Launcher → Service for Admin games; allowlist = game exe; recursion-safe elevate | **Partial** — Security **2.7b** SteamService IFEO + **2.8** sync from `resolved-appids` `@ADMIN` (`Sync-NextGpuGameIfeoFromAllowlist.ps1`); Steam Client Service owns installscript |
| **1e / P1** | Minimize `@ADMIN` games; Play-time RX binaries where possible; Steam feature lockdown (Non-Steam / browse) | Planned |
| **2a** | **MI for non-Steam launchers** + AppLocker MI + WDAC Option 13 + services (gold image) | **First App Control step** |
| **2b** | AppLocker for `nextGPU`: deny **execute** from Downloads/Desktop/Temp (etc.); **keep download/write** to user paths | Planned |
| **2b+** | **LOLBin** AppLocker rules for `nextGPU` (Audit→Enforce; gold-image tuned list) + **PowerShell CLM** for `nextGPU` only | **To build** (locked P1; after/with 2b, after P0) |
| **3** | WDAC publisher + protected FilePath (incl. Steam library), UMCI Audit→Enforce | Planned |
| **4** | Shell deny-all: AppLocker deny cmd/powershell/`pwsh` for `nextGPU` (`Apply-NextGpuAppControl.ps1 -Profile Shell`) | **To build** (Audit→Enforce; with 2b+) |
| **P2** | Gold-image PrivescCheck/accesschk (A6); driver blocklist / prune (A5); patch/HVCI policy (A4) | Planned |
| **⊥** | Hash-per-game, SteamVerify→hash-allow primary, MI-Steam, MI-per-game EXE, Launch Options as enforcement, process watchdog, fleet steamcmd-owner as default update | **Won’t do** |

---

## 9. Out of scope here (see SECURITY-AUDIT)

- F-04 plaintext CF/AWS secrets in logs  
- F-05 Moonlight default credentials  
- F-06 allowlist file integrity beyond ACL  
- Cloudflare DNS/tunnel hygiene (ops checklist, not launch control)  
- Full A4/A5 runbooks (patch rings, driver SKUs) — tracked as **P2** in §7.5, detail may live in ops docs  

---

## 10. One-paragraph summary

**Locked Steam flow:** create local non-admin **`nextGPU-steam`** in group **`NextGPUSteam`**; Sunshine / Service run Steam **as that user**; ACL **denies** new library / new `common` folders for NextGPUSteam and disk-denies **NextGPURestricted** on game drives; existing game-folder Modify stays so Steam can Update without Admin; **`nextGPU` must not write Steam/library**; **`nextGPU-steam` is blocked from other users’ folders**. **NextGPU-Admin** is for Service elevate (**hidden** on lock screen; interactive logon stays allowed for handoff); **NextGPU-Authority** is ops interactive setup. Steam Client Service runs installscript; Security **2.7b** helps SteamService.exe. Non-Steam Admin games go **IFEO → NextGPU.Launcher → pipe `NextGPUControl` → Service** (Security **2.8**). Launch Options are not trusted. Session control is **one AppID + session ACL** without a process watchdog; **pre-session verify must pass before enter session**. **Managed Installer** first for **non-Steam** launchers only; Steam is never MI. AppLocker / LOLBin / CLM remain P1 for `nextGPU` (Security tab **3** is shown but unavailable until App Control is turned on). EndSession recreates the three users and wipes Steam profile/userdata. Residual ≈ RCE/in-process when §7.1 holds. **P0 leftovers:** Sunshine harden, service-folder ACL (script removed), LAPS. We **reject** Steam-as-`nextGPU`, hash-per-game, MI-Steam, and steamcmd-owner as default update. Shipping path already launches Steam as `nextGPU-steam` (not Admin).
