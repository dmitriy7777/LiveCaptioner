# Persistent diagnostics and TinyASR queue correction

## Investigated incident — 2026-12-29

The existing session log at 00:46:34 was available after exit. Recognition started at 00:47:37, reported Ukrainian language detections and triggered the queue-overload guard at 00:48:12. The UI then stopped its services and the app closed at 00:48:32. This establishes an overload-triggered stop; it does not establish a native deadlock or a process crash.

The old implementation imposed two independent limits: six seconds of samples and 128 packets. For 10 ms packets, 128 packets hold only 1.28 seconds, so a normal processing burst could trip the guard while the error incorrectly claimed more than six seconds were buffered. The original session log did not record packet size, actual queue duration or which limit was reached, so this exact mechanism cannot be proven retrospectively for that session.

`PcmAudioQueue` now bounds queued PCM16 by samples alone. Six seconds at 16 kHz means 96,000 samples / 192,000 PCM bytes, regardless of packet duration. Each packet must contain at least one complete sample, which also bounds packet overhead. Genuine six-second overload still stops recognition explicitly; audio is not silently dropped and latency is not allowed to grow indefinitely. The existing inference models, language-selection thresholds and decoding parameters are unchanged.

## What remains available after exit

- A unique log name per process/session, rotated at 2 MiB. Each entry is appended and the file is closed immediately rather than waiting for app exit to flush a buffer.
- Retention of up to 7 days, 30 files and 20 MiB total. Space for growth of the current segment is reserved when pruning. The oldest matching `livecaptioner-*.log` files directly in the log folder are deleted; unrelated files are untouched. Cleanup is best effort if another process locks a file.
- Cleanup at startup, segment rotation, every five minutes of logging and normal exit. Files remain after shutdown; if the app is closed for several days, cleanup runs at its next launch. No background cleanup service is installed.
- Default path: project-root `Logs`. On folder-permission failure: `%LOCALAPPDATA%\LiveCaptioner\Logs`. The Settings `Open logs` button opens the actual active directory.
- Console mirroring uses a bounded asynchronous queue. A selected/paused console cannot block audio callbacks or persistent file logging; only console copies may be dropped under console congestion.

## TinyASR progress information

A five-second heartbeat runs independently of the recognition worker and records:

- Received/processed audio duration and packet count, queued duration and packets.
- Time since the latest input, completed processing and nonempty text update (`-1` means none yet).
- Current stage and time spent there: model loading, waiting for audio, PCM conversion, voice detection, language identification, ASR load/restart/replay/stream/finalization.
- Latest packet duration and RMS signal level, plus unusually slow processing calls and worker start/stop summaries.

Audio-capture termination, exception details, process/runtime information and unhandled UI/process/task exceptions are recorded. New heartbeat diagnostics contain no audio files or subtitle text. A sustained backlog is also shown in the UI, and an overload message remains visible in the TinyASR panel after services stop. This improves diagnosis; it does not forcibly interrupt an unresponsive native call.

## Verification on the source computer

Run after installing the existing TinyASR runtime/models and preparing the existing FLEURS English fixture (`Tests/Artifacts/fleurs/en-1548.wav`):

```powershell
dotnet run --project Tests/DiagnosticsSmoke/DiagnosticsSmoke.csproj -p:RestoreFallbackFolders= -- C:\Projects\LiveCaptioner
```

The suite checks 1/10/100 ms packets retain exactly six seconds, reject excess input and drain without loss; packet accounting; age/count/size retention and rotation; unrelated-file preservation; prior-session persistence; and the total-size budget between rotations independently of the file-count limit.

The native regression feeds a real English recording as paced 10 ms packets while deliberately holding the recognition worker for 1.8 seconds during language detection. It must recover, drain and finalize the expected phrase without overload. It also checks that heartbeat diagnostics were persisted successfully. Models, test audio, logs and generated test artifacts remain outside Git.

All checks passed on 2026-12-29 on the source i7-4510U laptop. The existing `TinyAsrBench --smoke` suite also passed English/Russian/Ukrainian recognition, Stop finalization, missing-model/unsupported-language handling, restart after failed load, empty sessions and repeated Stop. Debug and Release builds had zero warnings/errors. These runs injected speech fixtures into the service; they did not reproduce the original external playback session or establish that every possible native stall is fixed.
