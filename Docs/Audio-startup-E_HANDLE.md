# Audio startup investigation — 2026-12-29

Resolved after reboot. The user confirmed that ordinary YouTube/player sound had also disappeared, then explicitly verified that restarting the computer restored sound and removed the LiveCaptioner startup error. No production audio-code change was required for this recovery. The exact underlying Windows/device fault remains undetermined.

The 02:27 session log shows TinyASR loading successfully, then Windows system-audio capture failing with COM `0x80070006` (`E_HANDLE`) in `IAudioClient.Initialize`, before any audio reached recognition. Cleanup completed normally. The local log remains in `Logs/livecaptioner-20261229-022708-350-11984-974f6cc93d944b02bdf789506842ed45-000.log` under the normal retention policy.

Direct NAudio probes reproduced the same failure without running TinyASR: three fresh default loopback opens, then both STA/MTA and standard/native-only loopback flags. The only active output was Realtek Speakers / Headphones, shared by all three default-device roles. Windows audio services were Running and PnP reported OK, despite playback and capture failing. The exact Windows/device cause remains undetermined.

If the error recurs, the local probe is available:

```powershell
dotnet run --project Tests/CaptureSmoke/CaptureSmoke.csproj -p:RestoreFallbackFolders=
```

Inspect each printed result; the diagnostic currently returns exit code 0 even when capture attempts fail. It briefly opens loopback and saves no audio. No volume/mute/device/service changes are performed.

No further investigation is pending for this incident. Recovery was verified by the user; the agent has not rerun capture after reboot. If the error returns, check ordinary playback and the Windows endpoint first, then consider application recovery/error reporting based on the new evidence. No production audio changes or service restarts were made during this investigation.

Full handoff: [AGENT_HANDOFF.md](../AGENT_HANDOFF.md). Application behavior remains at delivered commit `c12c1c6`; this follow-up includes the diagnostic source and updated context. Models, binaries, logs and generated artifacts remain excluded from Git.
