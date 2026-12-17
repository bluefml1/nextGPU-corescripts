# Security Audit — nextGPU Core Scripts

| Field | Value |
| ----- | ----- |
| **Scope** | `apps/NextGPU` (App, Core, Service, Launcher), `scripts/`, related configs under `config/` and PlayNiteWatcher |
| **Date** | 2026-11-24 |
| **Type** | Source-code / design review (static). No penetration test or runtime exploit validation. |
| **Audience** | Engineering / security follow-up for rental GPU hosts |
| **Hardening decisions** | [SECURITY-HARDENING-DECISIONS.md](SECURITY-HARDENING-DECISIONS.md) (AppID session, Steam ACL, AppLocker/WDAC phases) |

---

## 1. Executive summary

nextGPU is a **privileged Windows automation stack**: a SYSTEM service elevates launches as `NextGPU-Admin`, stores credentials under `%ProgramData%\nextGPU`, and runs elevated provisioning scripts. Several controls are already solid (DPAPI for `admincred.dat`, rental deny ACL, companion-config ownership checks, repo-path containment in `ScriptRunner`).

The highest risk was **local privilege escalation via the control named pipe**: any member of **Users** can connect, and an explicit `exe` field **bypassed the allowlist**, so a hostile or compromised `nextGPU` session could request arbitrary elevated launches. **F-01/F-02/F-03 are remediated** via pipe impersonation + allowlist/helpers policy (Users ACL kept for Playnite).

**Top actions (remaining):**

1. ~~Remove or gate the pipe `Exe` override~~ — done (privileged-only Exe; Users must match allowlist/helpers).
2. ~~Tighten pipe ACL / authenticated policy~~ — done (impersonation + allowlist; ACL still allows Users to connect).
3. Stop writing Cloudflare/AWS secrets in plaintext JSON/CMD under `logs/`.
4. Replace hard-coded Moonlight Web `test` / `test123` credentials.

---

## 2. Trust model (what we assume)

```text
┌─────────────────────────────────────────────────────────────┐
│ Operator / Authority (admin)                                 │
│  NextGPU.App → UAC / elevated scripts → RegisterMachine      │
└───────────────────────────┬─────────────────────────────────┘
                            │ writes secrets, installs service
                            ▼
┌─────────────────────────────────────────────────────────────┐
│ NextGPU.Service (SYSTEM)                                     │
│  CredentialService → admincred.dat (DPAPI LocalMachine)      │
│  LaunchPipeServer  \\.\pipe\NextGPUControl                   │
│  ElevatedLauncher → NextGPU.Launcher --as-admin (stdin pwd)  │
└───────────────────────────┬─────────────────────────────────┘
                            │ CreateProcessAsUser / WithLogonW
                            ▼
┌─────────────────────────────────────────────────────────────┐
│ Streaming user: nextGPU (renter session)                     │
│  Sunshine / Playnite / Moonlight Web / games                 │
│  MUST NOT obtain NextGPU-Admin or SYSTEM                     │
└─────────────────────────────────────────────────────────────┘
```

**Assets worth protecting**

| Asset | Location / mechanism |
| ----- | -------------------- |
| NextGPU-Admin password | `%ProgramData%\nextGPU\admincred.dat` (DPAPI) |
| Cloudflare API token, AWS register API key | UI → `logs\register-machine-ui-config.json` → env via `.cmd` |
| Vendor shutdown API key | ProgramData secrets helper |
| Elevated launch capability | Named pipe + `ElevatedLauncher` |
| Allowlist of launchable apps | Sunshine `resolved-appids.txt` / JSON |
| Companion elevated helpers | `%ProgramData%\nextGPU\launch-companions.json` |

**Threat actors considered**

- Malicious or malware-infected **renter** (`nextGPU` user) on the host.
- Compromised process in the streaming session (browser, game overlay).
- Operator mistakes (leftover secret files, weak passwords).
- Supply/config tampering of allowlist or companion JSON (if ACLs fail).

---

## 3. Positive controls (keep these)

| Control | Where | Notes |
| ------- | ----- | ----- |
| DPAPI + ACL on admin credential | `CredentialService.cs`, `NextGPU-AdminCredential.ps1`, `Repair-NextGpuAdminCredAcl.ps1` | LocalMachine encrypt; SYSTEM + Administrators allow; **explicit deny for nextGPU** |
| Password not on command line | `ElevatedLauncher` → stdin; `NextGPU.Launcher` | Better than argv; password wiped after use (best-effort) |
| Companion config trust | `LaunchCompanionService.IsConfigTrusted` | Rejects file if non-admin can write / wrong owner |
| Script path jail | `ScriptRunner.ResolveUnderRepo` | Relative scripts cannot escape repo root |
| Allowlist for AppID path | `AllowlistService` | Normal launches map ID → exe from Sunshine export |
| Password policy in UI | Register / Bypass pages | Minimum length 12 |
| Rental disk ACLs | `Create-Z-Partition.ps1` | Users RX + delete deny for restricted group |

---

## 4. Findings

Severity guide: **Critical** = easy path to admin/SYSTEM or mass secret theft; **High** = likely isolation or secret break; **Medium** = weak crypto/ACL/logging; **Low** = hardening.

### F-01 — Critical: Pipe `Exe` override bypasses allowlist (local → Admin)

**Location:** `apps/NextGPU/NextGPU.Service/LaunchPipeServer.cs` (`HandleLaunch`)

**Evidence:** If `request.Exe` is set, the service builds a `ResolvedApp` from the client and skips `_allowlistService.Map`. Op `launch-elevated` sets `RunAsAdmin` and calls `_elevatedLauncher.LaunchElevated`.

**Impact:** Any process that can talk to `\\.\pipe\NextGPUControl` can ask the SYSTEM service to launch **arbitrary executables as NextGPU-Admin** (full local admin). Combined with F-02, this is a **renter → Admin** escalation on a rental host.

**Recommendation:**

- Remove production `Exe` override, **or** allow it only for callers that prove Administrators/SYSTEM (e.g. pipe impersonation + SID check).
- Default path: **AppID-only** + allowlist; reject unknown IDs.
- If smoke tests need override, gate with a compile-time / ProgramData admin-only flag that defaults off.

**Remediation (2026-11-24):** Fixed. Pipe client is impersonated; free `Exe` override is **privileged-only** (SYSTEM/Administrators). Non-privileged callers must use AppID allowlist map or exact `Exe`+`Args` match via `AllowlistService.TryMapByLaunch` / admin-owned `%ProgramData%\nextGPU\elevated-helpers.json` (Playnite logon). Elevation for Users follows allowlist/`RunAsAdmin` only.

---

### F-02 — Critical: Named pipe ACL grants Builtin Users ReadWrite

**Location:** `LaunchPipeServer.CreatePipeServer`

**Evidence:** ACL allows `LocalSystem`, `BuiltinAdministrators`, and **`BuiltinUsers`** (`ReadWrite | CreateNewInstance`). Comments note this was required so nextGPU/Playnite wrappers can connect.

**Impact:** The renter account is a normal Users member, so it can open the control pipe and send `launch` / `launch-elevated` messages. Intentional for elevating games, but unsafe with unrestricted `Exe` (F-01) and loose arg overrides (F-03).

**Recommendation:**

- Prefer: Users may only send `launch` for allowlisted AppIDs that are **not** marked `@ADMIN`, and elevated ops only from admin-signed clients; **or**
- Split pipes: restricted “user launch” vs admin-only “elevated control”; **or**
- Impersonate client (`GetImpersonationUserName` / token SID) and enforce policy per SID before elevate.

**Remediation (2026-11-24):** Mitigated (policy). Users remain on the ACL (Playnite/nextGPU must connect). Authorization is now **impersonation + allowlist/helpers policy** (see F-01/F-03). Arbitrary elevate is denied for non-privileged callers.

---

### F-03 — High: Client can override allowlisted `Args` / `WorkingDir`

**Location:** `LaunchPipeServer.HandleLaunch`

**Evidence:** After a successful allowlist map, non-empty `request.Args` or `WorkingDir` replaces allowlisted values while keeping the same exe.

**Impact:** Argument injection into elevated or session launches (e.g. extra flags, alternate CWD with planted DLLs) even when exe is allowlisted.

**Recommendation:** Ignore client `Args`/`WorkingDir` in production, or allow only a strict allowlisted subset of flags per AppID. Prefer args from `resolved-appids.json` only.

**Remediation (2026-11-24):** Fixed for non-privileged callers — client `Args`/`WorkingDir` are ignored after allowlist resolve. Privileged callers may still override for smoke/operator tooling.

---

### F-04 — High: Plaintext API secrets in register UI config / vars CMD

**Location:**

- `RegisterMachineLauncher.cs` — writes `logs\register-machine-ui-config.json`
- `RegisterMachineFormConfig` — `cfApiToken`, `apiKey`, `vendorShutdownApiKey` as plaintext JSON fields (only admin password is DPAPI-wrapped)
- `Import-RegisterMachineConfig.ps1` — emits `set "CF_API_TOKEN=..."`, `set "API_KEY=..."` into `register-machine-vars.cmd`
- `RegisterMachine_Beta.bat` — deletes JSON after import (~113), but secrets still exist on disk/in env during setup; EndSession still searches leftover UI config (`NextGpuEndSessionCommon.ps1`)

**Impact:** Any admin or malware with read access to repo `logs\` (or a failed/partial delete) obtains Cloudflare tunnel/DNS and AWS registration keys. Tokens in `.cmd` and process environment increase leak surface (crash dumps, transcripts, backup copies).

**Recommendation:**

- Encrypt all secrets with DPAPI (CurrentUser for UI handoff, then LocalMachine for service/scripts), same pattern as admin password.
- Prefer named pipe / stdin handoff instead of JSON on disk.
- Always wipe JSON + vars CMD; ACL `logs\` to Administrators only; never leave secrets for EndSession fallback—use ProgramData secret store only.
- Scrub tokens from console output / setup logs.

---

### F-05 — High: Hard-coded Moonlight Web credentials `test` / `test123`

**Location:**

- `scripts/provisioning/RegisterMachine_Beta.bat` (~554)
- `scripts/provisioning/Update-NextGpuStreamingStack.ps1` (~258)

**Evidence:** HTTP login body `{"name":"test","password":"test123"}` used during setup/stack update.

**Impact:** If Moonlight Web retains these credentials after provisioning, anyone who can reach the local (or tunneled) UI can authenticate with a well-known password. Even localhost-only is risky on a multi-user rental machine.

**Recommendation:** Generate a strong random password at install; store under ProgramData with ACL; rotate on each register/update; never commit or hard-code defaults. Confirm post-setup that default accounts are disabled.

---

### F-06 — Medium: Allowlist file integrity (`resolved-appids.txt`)

**Location:** `AllowlistService` — reads `C:\Program Files\Sunshine\config\resolved-appids.txt`; `@ADMIN` marker forces elevated launch.

**Impact:** If a non-admin can modify that file (mis-ACL, writable share, compromised export tool), they can point AppIDs at arbitrary exes and/or mark `@ADMIN`, then trigger launch via the pipe.

**Recommendation:** Ensure Sunshine config dir is writable only by SYSTEM/Administrators. Optionally HMAC or signature check before load; log and refuse paths outside expected game roots.

---

### F-07 — Medium: Managed password lifetime / logging adjacent surfaces

**Location:** `CredentialService.ReadAdminPassword` returns `string`; `ElevatedLauncher` logs launcher cmdline (exe/args, not password) and stdout snippets.

**Impact:** Plaintext password exists in GC heap until wiped; incomplete wipe on interned/copied strings. Debug pipe payloads (`Received: {Json}`) could log sensitive args if clients put secrets in `Args`.

**Recommendation:** Prefer `SecureString` / pinned buffers end-to-end; never log full pipe JSON at Information; redact args. Avoid logging full command lines that include user-controlled paths with secrets.

---

### F-08 — Medium: Operator Actions page = large elevated attack surface

**Location:** `ActionsPage.xaml.cs`, `ScriptRunner` — many buttons run batch/PowerShell with `elevated: true` and `ExecutionPolicy Bypass`.

**Impact:** Expected for operators, but if NextGPU.App runs while a renter can interact with the console, or if the repo is world-writable, script swap → code exec as admin. Path jail helps only if the **file content** is trusted.

**Recommendation:** Repo and `scripts\` ACL: Administrators + SYSTEM write only. Prefer signed scripts or hash pinning for production hosts. Do not leave an elevated NextGPU.App session unlocked on a rental desk.

---

### F-09 — Low: DPAPI scope mismatch during register handoff

**Location:** `RegisterMachineDialog.EncryptWithDpapi` uses `DataProtectionScope.CurrentUser`; service/store path prefers `LocalMachine`.

**Impact:** By design for elevated store step, but a failed handoff or leftover encrypted blob is confusing and may encourage insecure workarounds. CurrentUser blob in `logs\` is still sensitive if that user profile is stolen.

**Recommendation:** Document clearly; delete UI config immediately; prefer LocalMachine encrypt when already elevated.

---

### F-10 — Low: RDP enabled during provisioning

**Location:** `RegisterMachine_Beta.bat` (~1249) enables Terminal Services / firewall RDP group.

**Impact:** Broader remote admin surface if Network Level Auth / account hardening is incomplete.

**Recommendation:** Confirm NLA stays on, only Authority/Admin may RDP, and renters cannot. Prefer jump-host / vendor policy over always-on RDP if not required.

---

## 5. Finding summary table

| ID | Severity | Title |
| -- | -------- | ----- |
| F-01 | Critical | Pipe `Exe` bypasses allowlist → arbitrary Admin launch |
| F-02 | Critical | Pipe ACL allows Builtin Users |
| F-03 | High | Client Args/WorkingDir override on allowlisted apps |
| F-04 | High | Plaintext CF/AWS secrets in logs JSON / vars CMD |
| F-05 | High | Hard-coded Moonlight `test` / `test123` |
| F-06 | Medium | Allowlist file tampering → elevate arbitrary exe |
| F-07 | Medium | Password/string lifetime and verbose logging |
| F-08 | Medium | Elevated operator scripts + writable repo risk |
| F-09 | Low | DPAPI CurrentUser handoff leftovers |
| F-10 | Low | RDP enablement at provision time |

---

## 6. Suggested remediation order

1. **Ship a service hotfix:** deny `Exe` override for non-admin pipe clients; stop honoring client Args overrides; optionally tighten pipe ACL.
2. **Secret hygiene:** DPAPI (or OS secret store) for CF/AWS/vendor keys; wipe UI config + vars CMD; ACL `logs\`.
3. **Moonlight credentials:** unique strong password per host; remove `test123` from scripts.
4. **Hardening:** lock Sunshine config + repo ACLs; review companion + allowlist write paths; reduce logging of request bodies.
5. **Follow-up:** schedule a **runtime** verification (as `nextGPU`): attempt pipe elevate with custom exe — expect **deny** after fixes; confirm `admincred.dat` denied; confirm leftover JSON absent.

---

## 7. Out of scope / next audit passes

Not covered in this pass:

- Full review of every `.ps1` / `.bat` for injection (quote escaping, `Invoke-Expression`).
- Network exposure via Cloudflare Tunnel / Sunshine ports (TLS, auth, pin).
- Binary supply chain (downloaded installers, NSSM, ViGEm, etc.).
- Formal penetration test on a gold image as the renter user.
- Playnite extension / SteamLibrary template code beyond allowlist interaction.

---

## 8. How to re-audit (checklist)

Use this when repeating the audit after fixes:

- [ ] Grep for `request.Exe`, `launch-elevated`, `PipeAccessRule`, `BuiltinUsers`
- [ ] Grep for `cfApiToken`, `API_KEY`, `password`, `admincred`, `Protect(`
- [ ] Trace one elevated launch: pipe → allowlist → credential → launcher
- [ ] Trace register: UI → disk → Import → env → cloud APIs → wipe
- [ ] As `nextGPU`: try read `admincred.dat` (must fail); try pipe elevate of `cmd.exe` (must fail after F-01/F-02 fix)
- [ ] As `nextGPU`: Playnite Play / allowlisted Steam `-applaunch` elevate still succeeds; Playnite logon works after `Register-PlayniteLogonTask.ps1` writes `elevated-helpers.json`
- [ ] As `nextGPU`: AppID launch with spoofed `args`/`workingDir` uses allowlist values only
- [ ] Confirm `%ProgramData%\nextGPU\elevated-helpers.json` is not writable by `nextGPU`
- [ ] Confirm Moonlight/Sunshine default passwords are not `test123`
- [ ] Confirm `logs\register-machine-ui-config.json` does not persist secrets

---

## 9. Document control

| Version | Date | Notes |
| ------- | ---- | ----- |
| 1.0 | 2026-11-24 | Initial static audit of nextGPU core source |
| 1.1 | 2026-11-24 | F-01/F-02/F-03 remediated: pipe impersonation + allowlist/helpers policy |

*This document identifies design and implementation risks from source review. It does not include exploit code or step-by-step attack procedures.*
