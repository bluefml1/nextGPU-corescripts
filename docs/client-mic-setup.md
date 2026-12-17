# Client microphone (Steam Streaming Microphone)

Renter browser mic → WebRTC Opus → Moonlight Web `streamer` → WASAPI/cpal into **Speakers (Steam Streaming Microphone)** → apps capture **Microphone (Steam Streaming Microphone)**.

## Host prerequisites

1. Steam audio drivers available from the Steam client folder on **any drive** (`<Steam>\drivers\Windows10\<arch>\SteamStreamingMicrophone.inf` + `SteamStreamingSpeakers.inf`). Discovery uses registry / `NEXTGPU_STEAM_INSTALL_PATH` / CommonProgramFiles / fixed-drive scan — not C: only. Speakers INF alone does not create the capture endpoint.
2. Run elevated: `scripts\drivers\Install-SteamStreamingMic.ps1`
3. Confirm in `mmsys.cpl` → **Recording**: **Microphone (Steam Streaming Microphone)**
4. Keep Sunshine game audio on **VAD** or **Steam Streaming Speakers** — never route Sunshine `audio_sink` to the Steam **Microphone** pair.

### Win11 “KS but no WASAPI” (seen on 24H2 / build 26200)

Diag can show PnP OK, `SteamStreamingMicrophone` **RUNNING**, and KS DeviceClasses present, but **no** MMDevices/AudioEndpoint named Steam. AudioEndpointBuilder never creates a WASAPI device, so Discord/`cpal` cannot open Steam Streaming Microphone.

**Fallback:** Install **VB-Cable** (App → VDD-VAD → Audio → Install VAD Fallback). Streamer renders to **CABLE Input**; set default recording to **CABLE Output**. Re-run Client Mic Install/Verify — expect **warn** with `sink=vb-cable`.

## Operator UI

NextGPU App → **VDD-VAD**:

| Tab | Actions |
|-----|---------|
| Display (VDD) | Install VDD/VAD, Verify VDD |
| Audio (VAD) | Install / Fallback, Verify VAD |
| Client Mic | Install Steam Streaming Mic, Verify, Set/Restore default recording, Register Client Mic logon task, Open Sound settings |

Dashboard shows a **ClientMic** chip next to VDD/VAD.

## Renter UI (Moonlight Web)

1. Settings → Audio → **Send Microphone to Host** (enable **before** starting the stream).
2. Allow browser microphone permission (HTTPS required).
3. During stream, HUD **Mic** button mutes/unmutes (`track.enabled` only).

## Session automation

- `nextGPU-ClientMicLogon` runs `Invoke-ClientMicLogonSetup.ps1` 10 seconds after **nextGPU** logs on. It sets the default recording device to Steam Streaming Microphone and the shared format to 2 ch / 32-bit / 48000 Hz. Register it with `scripts/tasks/Register-ClientMicLogonTask.ps1` or **Register all tasks**.
- `startSession.ps1` starts the same default-recording update **in the background** (must not block Moonlight’s ~15s session prep).
- `endSession.ps1` restores the previous default the same way (non-blocking).
- State file: `%ProgramData%\nextGPU\client-mic-default-recording.json`.
- Logon log: `%ProgramData%\nextGPU\logs\client-mic-logon.log` and `logs\client-mic-logon.log`.

## Scripts

| Script | Purpose |
|--------|---------|
| `scripts/drivers/Install-SteamStreamingMic.ps1` | Install/verify drivers |
| `scripts/drivers/Test-SteamStreamingMic.ps1` | JSON verify for App UI |
| `scripts/drivers/Set-ClientMicDefaultRecording.ps1` | Set or `-Restore` default capture |
| `scripts/drivers/Invoke-ClientMicLogonSetup.ps1` | Logon retry wrapper for the default capture setup |
| `scripts/tasks/Register-ClientMicLogonTask.ps1` | Register `nextGPU-ClientMicLogon` |
| `scripts/drivers/Test-VddVadHostStatus.ps1` | JSON verify for VDD/VAD tabs |

## Smoke test

1. Deploy updated `moonlight-web` (you build).
2. Install/verify Steam mic on host.
3. Enable mic in Moonlight settings → start Desktop → speak → Recording meter moves → Discord hears you.
4. Mute HUD; EndSession; confirm default recording restored.
