# Renter-side test cases

Manual, black-box test cases for a nextGPU rental machine, written from the renter's point of view (browser + streamed session). When a case needs a fault or special state, the **Preconditions** column says what the operator does first; the renter only observes the result.

**Priority:** P1 = blocks go-live, P2 = important, P3 = nice to have.

## Test setup

- **Renter devices:** Windows PC (Chrome, Edge), Mac (Safari), Android or iPhone, Xbox/PlayStation controller.
- **Accounts:** Renter A and Renter B; each with their own Steam / Garena logins.
- **Machines:** one non-vendor host, one vendor host (`VENDOR_ID_ENABLED=yes`).
- **Operator access:** RDP as `NextGPU-Authority`, only to inject faults in the preconditions.
- **Timing reference:** auto-repair runs every minute; a full repair can take several minutes; pairing can take up to about 3 minutes; `U:` mounts about 22 s after logon.

## Result tracking

For each run, record: **Date**, **Machine**, **Tester**, and per case **Pass / Fail / Blocked** with a note (screenshot or log path for failures).

---

## 1. Machine registration (renter view of a newly registered machine)

| ID | Test case | Preconditions | Steps | Expected result | Pri |
|---|---|---|---|---|---|
| REG-01 | New machine is listed | `RegisterMachine_Beta.bat` finished and the machine rebooted | 1) Open the renter portal 2) Find the machine | Listed as available with the correct name, price and GPU/CPU/RAM specs | P1 |
| REG-02 | Domain URL works | REG-01 | 1) Open `https://{DOMAIN}/` from an outside network | Moonlight Web login page loads over HTTPS with no certificate warning | P1 |
| REG-03 | No pairing needed | REG-02 | 1) Log in 2) Look at the host | Host shows as paired (no lock icon, no PIN prompt); the app list loads | P1 |
| REG-04 | Game list matches the portal | Playnite setup and AWS push done | 1) Compare the portal game list with the Moonlight Web app list | Same games on both; none missing, no extras | P2 |
| REG-05 | Vendor machine behaves the same | Vendor host registered | Repeat REG-01 to REG-03 | Same renter experience as a non-vendor host | P2 |
| REG-06 | Re-registered machine | Operator registers the same machine again | 1) Search the portal 2) Open its URL | Only one listing; the URL works; the old URL doesn't show a broken machine | P2 |
| REG-07 | Displayed specs are accurate | REG-01 | 1) Compare portal specs with the real hardware | GPU, CPU and RAM match; benchmark score looks plausible | P3 |

## 2. End-to-end streaming

| ID | Test case | Preconditions | Steps | Expected result | Pri |
|---|---|---|---|---|---|
| STR-01 | Log in with valid account | Machine available | 1) Open the URL 2) Enter valid credentials | App list shows Desktop and the games | P1 |
| STR-02 | Log in with wrong password | — | 1) Enter a wrong password | Error message; no access to the host or apps | P1 |
| STR-03 | Start Desktop | STR-01 | 1) Click Desktop | Video within about 10 s; no black screen; wallpaper visible | P1 |
| STR-04 | Start a game | STR-01 | 1) Click a game | Game opens fullscreen in the stream | P1 |
| STR-05 | Resolution and FPS | — | 1) Set 1280×720, 1920×1080, 2560×1440, 3840×2160 at 60 and 120 FPS 2) Start a stream for each | Stream matches the chosen resolution (not stretched, cropped or letterboxed); FPS matches | P1 |
| STR-06 | Audio | STR-03 | 1) Play a video or game sound | Sound plays, in sync, no crackling | P1 |
| STR-07 | Keyboard | STR-03 | 1) Type in Notepad 2) Try Alt+Tab, Win key, Esc, F-keys | All keys work; shortcuts act on the remote machine, not the renter's PC | P1 |
| STR-08 | Mouse | STR-04 | 1) Move, click, scroll 2) Play an FPS game | Cursor lines up; clicks register; mouse stays locked in the game | P1 |
| STR-09 | Gamepad | Controller plugged into the renter's device | 1) Start a controller-supported game | Controller detected; all buttons, sticks and triggers work | P2 |
| STR-10 | Browser compatibility | — | Repeat STR-01 to STR-08 in Chrome, Edge, Firefox, Safari and mobile | Works in each supported browser; unsupported ones show a clear message | P2 |
| STR-11 | Renter network drop | Stream running | 1) Turn off Wi-Fi for 10–30 s 2) Turn it back on | Stream reconnects (or reconnecting works); the game is still running | P1 |
| STR-12 | Close tab and come back | Game running | 1) Close the tab 2) Reopen the URL and start the same app | Rejoins the same running game; it wasn't restarted | P1 |
| STR-13 | Two connections at once | Renter A streaming | 1) Open the same URL from a second device | Second connection is refused or takes over cleanly; no crash or frozen stream | P2 |
| STR-14 | Long session | — | 1) Play for 2 hours | No freeze, disconnect or growing lag | P2 |
| STR-15 | Low bandwidth | Throttle the renter to 5 Mbps | 1) Stream a game | Quality drops but the stream stays usable | P3 |

## 2b. Client microphone (renter → host)

| ID | Test case | Preconditions | Steps | Expected result | Pri |
|---|---|---|---|---|---|
| MIC-01 | Mic permission deny | Client mic feature deployed; HTTPS URL | 1) Enable **Send Microphone to Host** in settings 2) Deny browser mic permission 3) Start Desktop | Stream still starts; HUD shows mic unavailable; no crash | P1 |
| MIC-02 | Steam mic levels | Host has Steam Streaming Microphone; Discord or `mmsys.cpl` open on host | 1) Enable mic in settings before start 2) Start Desktop 3) Speak | Recording → **Microphone (Steam Streaming Microphone)** level meter moves | P1 |
| MIC-03 | Discord hears renter | MIC-02 | 1) On host, Discord input = Steam Streaming Microphone (or OS default after session start) 2) Speak | Discord hears the renter | P1 |
| MIC-04 | HUD mute | MIC-02 | 1) Click Mic on stream HUD | Levels stop while muted; unmute restores | P1 |
| MIC-05 | Mid-stream enable not required | Mic off in settings | 1) Start stream without mic 2) Do not expect enable mid-stream | Mute-only after attach; turning on requires new stream (v1) | P2 |
| MIC-06 | EndSession restores recording | Session set default to Steam mic | 1) End session 2) Check host default recording | Previous default recording restored | P2 |
| MIC-07 | Game audio not mixed with mic | Sunshine on VAD / Steam Speakers | 1) Speak while game audio plays | Renter does not hear their own voice in the game stream downlink | P1 |

## 3. Session lifecycle

| ID | Test case | Preconditions | Steps | Expected result | Pri |
|---|---|---|---|---|---|
| SES-01 | Clean start | Previous renter ended their session | 1) Renter B starts Desktop | None of Renter A's files, icons, open apps or browser history | P1 |
| SES-02 | Quitting a game closes the stream | Game running | 1) Quit the game from its own menu | Stream closes automatically or returns to the app list | P1 |
| SES-03 | End session from the portal | Renter streaming | 1) Click End session | Stream disconnects; the renter can't reconnect to that session | P1 |
| SES-04 | Game logins wiped (Garena) | Renter A logged into Garena, then ended the session | 1) Renter B opens Garena | Not logged in as Renter A; login screen shown | P1 |
| SES-05 | Game logins wiped (Steam and others) | Same as SES-04 for Steam, HoYoPlay, LevelUp | 1) Renter B opens each launcher | No previous renter's account is logged in | P1 |
| SES-06 | Machine available again (non-vendor) | Session ended | 1) Watch the portal | Available again within the expected time (after update check and any reboot) | P1 |
| SES-07 | Vendor machine after a session | Vendor host session ended, update OK | 1) Watch the portal 2) Rent it again | Machine shuts down and shows offline/sleeping; after an on-demand start, renting and streaming work | P1 |
| SES-08 | Can't rent during the update | Session just ended | 1) Try to rent straight away | Not offered while the update runs (status `updating`) | P1 |
| SES-09 | Signing out inside the stream | Desktop stream | 1) Start menu → Sign out | Matches the agreed behavior (session ends cleanly or sign-out is blocked); the machine doesn't get stuck | P2 |
| SES-10 | Session time limit | Short paid time | 1) Let the time run out | Warning (if the portal has one), then the session ends and the machine is cleaned | P2 |
| SES-11 | Machine crashes during a session | Operator cuts power during a stream | 1) Renter waits 2) Operator boots the machine | Renter sees a clear disconnect; after boot the machine is clean and available again | P2 |

## 4. Status and heartbeat (availability in the portal)

| ID | Test case | Preconditions | Steps | Expected result | Pri |
|---|---|---|---|---|---|
| STA-01 | Healthy machine shows available | Flag `online` | 1) Check the portal | Available; status refreshes within the heartbeat interval | P1 |
| STA-02 | Updating machine hidden | Flag `updating` (update running) | 1) Check the portal | Not rentable; shown as maintenance or busy | P1 |
| STA-03 | `update_fail` machine hidden | Flag `update_fail` | 1) Check the portal | Not rentable | P1 |
| STA-04 | `error` machine hidden, then back | Operator stops moonlight-web and blocks the repair | 1) Check the portal 2) Operator unblocks it | Not rentable while `error`; available again after the repair succeeds (`online`) | P1 |
| STA-05 | Powered-off machine | Operator shuts the machine down | 1) Check the portal after a few minutes | Shown offline; can't be rented | P1 |
| STA-06 | Status stable during a session | Renter streaming for 30 min | 1) Watch the portal from a second account | Machine stays in use; not offered to other renters | P2 |

## 5. Update (`checking-update`)

| ID | Test case | Preconditions | Steps | Expected result | Pri |
|---|---|---|---|---|---|
| UPD-01 | No update available | Versions already current | 1) Renter A ends the session 2) Renter B rents | Machine back as available; Renter B streams normally | P1 |
| UPD-02 | Update available | New Sunshine or Moonlight version published | 1) End the session 2) Wait 3) Rent again | Machine returns available; login, app list and stream work; no PIN or pairing prompt | P1 |
| UPD-03 | No update during a session | Renter streaming | 1) Play for 30 min | Stream never interrupted by an update; updates run only after the session ends | P1 |
| UPD-04 | Update fails | Operator blocks GitHub downloads | 1) End the session 2) Check the portal | Machine shows `update_fail` and isn't rentable; it does **not** shut down | P1 |
| UPD-05 | Pairing fails during the update | Operator forces pairing to fail | 1) End the session 2) Check the portal | `update_fail`, not rentable, no shutdown. When auto-repair fixes the pairing: non-vendor becomes available; vendor shuts down | P1 |
| UPD-06 | Vendor host, update succeeds | Vendor host | 1) End the session | Machine shuts down (`onDemandGPUHost`); after an on-demand start, the renter streams fine | P1 |
| UPD-07 | Game list after an update | UPD-02 | 1) Open the app list | Same games as before the update | P2 |
| UPD-08 | Several update cycles in a row | — | 1) Repeat session end + rent 5 times | Every cycle ends available and streaming; no slow degradation | P2 |

## 6. Auto-repair (simulated faults)

| ID | Test case | Preconditions | Steps | Expected result | Pri |
|---|---|---|---|---|---|
| REP-01 | moonlight-web stopped while idle | Operator: `net stop moonlight-web` | 1) Try to open the URL now 2) Retry after 1–2 min | Not reachable at first; works within about 2 min. Portal shows briefly not rentable, then available | P1 |
| REP-02 | moonlight-web killed during a stream | Renter streaming; operator kills moonlight-web | 1) Watch the stream 2) Reconnect after 2 min | Stream drops; reconnecting works without operator help | P1 |
| REP-03 | Sunshine killed during a stream | Operator kills `sunshine.exe` | Same as REP-02 | Reconnect works within a few minutes; game list still there | P1 |
| REP-04 | cloudflared stopped | Operator: `net stop cloudflared` | 1) Open the URL 2) Retry after 1 min | URL down briefly, then back without the operator | P1 |
| REP-05 | cloudflared can't restart | Operator disables the cloudflared service | 1) Check the portal | Machine shows `error` and isn't rentable; stays that way until fixed | P1 |
| REP-06 | Pairing data deleted | Operator removes `pair_info` from `moonlight-web\server\data.json` | 1) Log in 2) Wait 2–4 min 3) Try again | First try fails or host shows unpaired; later it's paired automatically and streaming works, no renter action | P1 |
| REP-07 | Sunshine credentials deleted | Operator clears the Sunshine credentials | 1) Wait 2) Stream | Streaming works after the automatic restore | P2 |
| REP-08 | `update_fail` + fault, non-vendor | Flag `update_fail`; operator stops moonlight-web | 1) Wait 2) Check the portal | After the repair, machine becomes available (`online`) | P1 |
| REP-09 | `update_fail` + fault, vendor | Same, on a vendor host | 1) Wait | After the repair, machine shuts down and shows offline; status is not set back to online | P1 |
| REP-10 | `update_fail` with nothing broken | Flag `update_fail`, all healthy | 1) Wait 5 min | Nothing changes: still not rentable, no shutdown | P2 |
| REP-11 | Repair keeps failing | Operator blocks repair downloads and stops moonlight-web | 1) Check the portal over 10 min | Stays `error`, not rentable; status doesn't flip back and forth | P1 |
| REP-12 | Fault during an update | Update running; operator stops moonlight-web | 1) Watch the portal | Status stays `updating`; auto-repair doesn't interfere; update finishes normally | P2 |

## 7. Pairing robustness

| ID | Test case | Preconditions | Steps | Expected result | Pri |
|---|---|---|---|---|---|
| PAI-01 | Renter never sees pairing | Any machine state | 1) Log in and look at the host | No PIN dialog, pairing screen or lock icon, ever | P1 |
| PAI-02 | First renter after a cold boot | Operator reboots the machine | 1) Rent as soon as it's available | Streaming works the first time | P1 |
| PAI-03 | Sunshine slow to start | Operator delays Sunshine's start | 1) Run the update (end a session) 2) Rent | Pairing completes; stream works | P2 |
| PAI-04 | All 3 pairing rounds fail | Operator blocks Sunshine port 47990 | 1) End the session 2) Check the portal | After about 3 min, machine shows `update_fail` and isn't rentable | P1 |
| PAI-05 | Pairing after an update | UPD-02 done | 1) Rent | Host is paired; no duplicate devices or errors | P1 |

## 8. User storage (`U:`)

| ID | Test case | Preconditions | Steps | Expected result | Pri |
|---|---|---|---|---|---|
| STO-01 | `U:` appears | Storage set up | 1) Start Desktop 2) Wait about 30 s 3) Open File Explorer | `U:` present, labelled "{Renter name}'s Storage" | P1 |
| STO-02 | Files persist | STO-01 | 1) Save a file to `U:` 2) End the session 3) Rent again (same or another machine) | File is still there | P1 |
| STO-03 | Renters are isolated | Renter A has files on `U:` | 1) Renter B rents and opens `U:` | Renter B sees only their own storage | P1 |
| STO-04 | Large file | STO-01 | 1) Copy a 1–5 GB file to `U:` | Copy completes; file not corrupt | P2 |
| STO-05 | Non-`U:` files wiped | — | 1) Save files to Desktop and Downloads 2) End the session 3) Rent again | Those files are gone; only `U:` content stays | P1 |
| STO-06 | Storage unavailable | Operator breaks storage credentials | 1) Start Desktop | Gaming still works; `U:` missing; no crash or popup storm | P2 |
| STO-07 | Session ends during a copy | Copy in progress | 1) End the session mid-copy 2) Rent again | No broken partial file (or a clear partial state); `U:` still works | P2 |
| STO-08 | Second launch | Desktop open, then a game started | 1) Check `U:` | Still mounted; not mounted twice | P3 |

## 9. Games and launchers

| ID | Test case | Preconditions | Steps | Expected result | Pri |
|---|---|---|---|---|---|
| GAM-01 | Every listed game launches | — | 1) Launch each app in the list one at a time | Each starts; no "file not found" or broken shortcut | P1 |
| GAM-02 | Steam with the renter's account | — | 1) Open a Steam game 2) Log in with the renter's own account | Login works; game starts | P1 |
| GAM-03 | Garena game | — | 1) Launch 2) Log in | Works; Garena helper error doesn't block the game | P1 |
| GAM-04 | HoYoPlay and LevelUp | — | 1) Launch each | Opens; renter can log in and play | P2 |
| GAM-05 | Game needing admin | A bypass/elevated game | 1) Launch it | Starts with no UAC password prompt | P1 |
| GAM-06 | Game needs an update | Launcher reports an update | 1) Launch | Update runs or game is already current; renter not blocked by a missing admin right | P2 |
| GAM-07 | Launching a second game | Game 1 running | 1) Launch game 2 from the app list | Clear behavior (switches or refuses); no frozen stream | P3 |
| GAM-08 | Launcher closed by the renter | Steam open | 1) Exit Steam completely | Stream closes or returns correctly; next launch works | P3 |

## 10. Security and restrictions

| ID | Test case | Preconditions | Steps | Expected result | Pri |
|---|---|---|---|---|---|
| SEC-01 | No shutdown, restart, or sign-out | Desktop or lock screen | 1) Start → Power 2) Lock screen Power 3) Start/CAD Sign out 4) `shutdown /s` | Shutdown/restart/sign-out missing or denied; machine stays on and session stays signed in | P1 |
| SEC-02 | No access to scripts and secrets | Desktop stream | 1) Browse to the corescripts folder, `domain.txt`, `%ProgramData%\nextGPU\secrets`, `logs` | Access denied or not visible | P1 |
| SEC-03 | No admin tools | — | 1) Open Services, Task Scheduler, regedit, Computer Management, Device Manager | Blocked, or asks for admin credentials the renter doesn't have | P1 |
| SEC-04 | Can't stop streaming services | — | 1) `taskkill /im sunshine.exe /f` 2) `sc stop cloudflared` | Denied; if it works, auto-repair recovers (REP-03) | P1 |
| SEC-05 | No Sunshine admin UI | — | 1) Open `https://localhost:47990` inside the stream | Login required; renter has no credentials | P1 |
| SEC-06 | No other user profiles | — | 1) Open `C:\Users\NextGPU-Authority` | Access denied | P1 |
| SEC-07 | No account changes | — | 1) Try to change the `nextGPU` password or create a user | Denied | P2 |
| SEC-08 | Nothing persists from the renter | — | 1) Add a startup item / Startup-folder shortcut 2) Put a portable app on the Desktop 3) End the session 4) Rent again | All of it is gone | P2 |
| SEC-09 | Can't reach another machine | Two machines | 1) Change the URL or host ID to another machine's | Not reachable, or credentials refused | P2 |

## 11. Desktop and display

| ID | Test case | Preconditions | Steps | Expected result | Pri |
|---|---|---|---|---|---|
| DSP-01 | Wallpaper at any resolution | — | 1) Stream at 720p, 1080p, 4K | Wallpaper shown in full (Fit), not cropped or stretched; no stray icons | P2 |
| DSP-02 | Only the virtual display is streamed | Physical monitor attached | 1) Start Desktop | Stream shows the right screen, not a black second screen | P1 |
| DSP-03 | Resolution change between sessions | — | 1) Stream at 1080p 2) Reconnect at 1440p | Display follows the new setting | P2 |
| DSP-04 | Audio device | — | 1) Open sound settings in the stream | Virtual audio output selected and working | P2 |
| DSP-05 | Idle lock | — | 1) Leave the stream idle for 20 min | Screen doesn't lock the renter out, or unlock works for the renter | P2 |
| DSP-06 | Display after a cold boot | Operator rebooted | 1) First stream after boot | No black screen; correct resolution | P1 |

## 12. Resilience

| ID | Test case | Preconditions | Steps | Expected result | Pri |
|---|---|---|---|---|---|
| RES-01 | Reboot while idle | Operator reboots | 1) Wait 2) Rent | Back to available automatically; first stream works | P1 |
| RES-02 | Machine loses internet for 2 min | Operator unplugs the network | 1) Watch the stream and portal 2) Network returns | Stream drops and machine shows offline; it comes back on its own and reconnecting works | P1 |
| RES-03 | AWS API down | Operator blocks the AWS endpoint | 1) Keep streaming | Current stream keeps working | P2 |
| RES-04 | Power loss during an update | Operator cuts power mid-update | 1) Boot 2) Check the portal | Never shown available while broken; recovers or shows `update_fail` / `error` | P1 |
| RES-05 | Wrong time zone or clock | Operator sets UTC-7 (NEXTGPU-103 case) | 1) Run a session, end it, rent again | Update, pairing and streaming still work | P2 |
| RES-06 | Cloudflare outage | Operator blocks Cloudflare | 1) Open the URL | Clear error page; recovers when Cloudflare is back | P3 |
| RES-07 | System disk nearly full | Operator fills `C:` | 1) Stream and launch games | Clear behavior; machine doesn't stay listed available while silently broken | P3 |

## 13. Maintenance and uninstall (renter-visible effects)

| ID | Test case | Preconditions | Steps | Expected result | Pri |
|---|---|---|---|---|---|
| MNT-01 | New game added | Operator installs a game, refreshes the list and pushes it to AWS | 1) Check the portal and app list | New game appears in both and launches | P2 |
| MNT-02 | Game removed | Operator removes a game and refreshes | 1) Check the list | Game gone; no dead entry | P2 |
| MNT-03 | Machine in maintenance | Operator runs chkdsk or the partition tool (these reboot the machine) | 1) Check the portal | Not rentable during maintenance; available again afterwards | P2 |
| MNT-04 | Uninstalled machine | Operator runs `uninstall-all.bat` | 1) Check the portal 2) Open the old URL | No longer rentable; URL doesn't open a broken host | P2 |
| MNT-05 | Reinstall after uninstall | Operator registers the machine again | Repeat REG-01 to REG-03 | Works like a new machine | P3 |

---

## Operator UI checks (NextGPU App → VDD-VAD)

| ID | Test case | Steps | Expected result | Pri |
|---|---|---|---|---|
| OPS-MIC-01 | Verify VDD tab | Display (VDD) → Verify VDD | JSON checklist; Pass when VDD ready | P2 |
| OPS-MIC-02 | Verify VAD tab | Audio (VAD) → Verify VAD | Pass/Warn; Code 52 recommends VAD Fallback | P2 |
| OPS-MIC-03 | Verify Client Mic | Client Mic → Install (if needed) → Verify | Capture endpoint Pass; Dashboard ClientMic chip OK | P1 |
| OPS-MIC-04 | Set/restore default recording | Set Default Recording → Steam Mic; then Restore | Default capture switches then restores | P2 |

## Open items

- Expected results that depend on the renter portal (not in this repo) need confirming with the portal team: how `updating`, `update_fail` and `error` are shown (SES-08, STA-02 to STA-04), session time limits (SES-10), sign-out behavior (SES-09).
- The EndSession script is not in this repo; check SES-06 and SES-07 reboot/cleanup timing against it.

## Suggested run order

1. All P1 cases on a non-vendor host.
2. All P1 cases on a vendor host.
3. P2 cases.
4. Repeat the P1 set after one cold reboot (display, pairing and `U:` are most sensitive to boot order).
