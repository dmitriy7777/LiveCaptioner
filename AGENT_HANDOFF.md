# LiveCaptioner Agent Handoff

Use this file to quickly restore project context in another Codex/agent session.

## Latest update — audio startup E_HANDLE resolved after reboot (2026-12-29)

- User reported a Start error screenshot: `The handle is invalid. (0x80070006 (E_HANDLE))`. User also confirmed ordinary YouTube/player audio had disappeared and requested saving context before reboot. **After reboot the user explicitly verified: sound returned, the startup error disappeared and everything works. Treat this incident as resolved; no further audio-backend changes or diagnostic runs are needed unless it recurs.**
- Actual log: `Logs/livecaptioner-20261229-022708-350-11984-974f6cc93d944b02bdf789506842ed45-000.log`. TinyASR successfully loaded (`mode=en`, Fast, 2 threads) at 02:27:16.003. Failure at 02:27:16.179 is in `NAudio.CoreAudioApi.AudioClient.Initialize` → `WasapiCapture.InitializeCaptureDevice/StartRecording` → `RealtimePcmAudioCapture.StartSystemAudio` line 87. No audio reached TinyASR. Failed-start cleanup completed and the app exited normally at 02:27:29.
- Reproduced outside LiveCaptioner with plain NAudio 2.3.0 loopback capture: all three fresh Start attempts failed with the same COM HRESULT. A second probe also failed on both STA and MTA, both standard NAudio loopback flags and native-only Loopback flags. Thus changing threads/automatic-conversion flags alone did not resolve it. Root cause of the Windows/device failure has not been established; do not claim a specific driver defect is proven.
- Only active output: `Speakers / Headphones (Realtek High Definition Audio)`, state Active; Console/Multimedia/Communications defaults all point to that same endpoint. AudioEndpointBuilder and Audiosrv report Running; AudioEndpoint/Media PnP report OK. These status checks do not establish working audio. Together with user-confirmed loss of playback, this points to a wider audio-system problem rather than the speaker-label code.
- Diagnostic source: `Tests/CaptureSmoke/CaptureSmoke.csproj` and `Program.cs`. .NET 8 Windows x64/WPF console, STA/MTA and flag comparisons; opens/stops loopback briefly, does not save audio or change volume/mute/devices. Run: `dotnet run --project Tests/CaptureSmoke/CaptureSmoke.csproj -p:RestoreFallbackFolders=`. It prints each result and currently returns 0 even if captures fail, so inspect the output rather than treating its exit code as a passing test.
- No production audio changes were made during the investigation; user reboot restored functionality. Explicit endpoint lifetime/retry/actionable startup error were considered but not implemented. Do not present retry as a proven fix or claim a specific driver defect was established. No audio services were restarted, no OS/audio/security settings changed, no computer reboot initiated by the agent. Models and previous speaker improvements remain unchanged.
- The user verified recovery after reboot; the agent has not rerun CaptureSmoke or started capture afterward. Keep the probe available only for recurrence. The screenshot also showed stale `Source: microphone` / `Loading TinyASR model...` after a failed system-audio start; improving that UI is an optional follow-up, not active work.
- Production behavior remains at `c12c1c6649346f9e7c580993b5351613bffcd663` (speaker continuity/boundaries). The user requested delivering the remaining diagnostic source, incident note `Docs/Audio-startup-E_HANDLE.md`, and updated context to GitHub main. This delivery changes documentation and adds the standalone probe; it does not change application audio behavior. Keep models/binaries/audio/logs/generated artifacts out of Git. Preserve saved user language/source choices; the affected run used explicit English and system audio.

## Previous update — speaker continuity and phrase boundaries (2026-12-29)

- User reported consecutive cards for the same speaker and openings attributed to the adjacent voice. Confirmed `SpeakerTranscript.Render` forcibly split on >2 s pause / >20 s duration. Removed those conditions: only a change of speaker ID starts a new card. No merge across a real intervening speaker.
- Found another boundary issue: changing an uncertain candidate overwrote its start, so confirmation/cancellation could leave an earlier Speaker ? interval. `SpeakerClustering` now keeps the complete uncertainty span. Optional `SpeakerTurn.ReplaceFromSeconds` lets `SpeakerTranscript` remove provisional history, restore the old voice until the corrected boundary and then apply the new ID. Text/word order is preserved.
- Added `SpeakerBoundaryRefiner`: on a confirmed old→new change only, compares five candidate positions (±1 s, 0.5 s steps) using 1.6 s voice contexts on each side and both known embeddings. Requires evidence for both directions; otherwise retains coarse timing. `OnlineSpeakerDiarizer` keeps eight seconds of processed PCM in memory for this, with no extra continuous waiting buffer. Refinement failure preserves speaker detection and uses the coarse boundary. Models, thresholds, ASR policy and settings are unchanged.
- Added `Tests/SpeakersSmoke/BoundaryChecks.cs` (`--boundary-audit after`), mono-card/uncertainty/refinement checks and WPF continuity assertion. Committed old classes from revision `07ff362` were built in an ignored local baseline helper. Same cached ASR words/times for A→B→A with gaps 0/.35/1.2 s: 140 words, wrong-voice counts 0/1/0→0/0/0. Original user audio was not saved, so exact original phrase attribution cannot be checked retrospectively. Detailed limits/reproduction: `Docs/TinyASR-speakers.md`.
- Final checks passed: deterministic continuity/uncertainty/early-late boundary tests; real boundary audit (0 wrong labels / 140 fixed words); isolated WPF settings/export/Clear plus one-card continuation across 20 seconds and a long pause; paced 41.58 s Auto EN/RU/UK service with IDs 1→2→3→4→1 and full drain. Final text matches the prior speaker-off reference, first text ~4.55 s including leading silence, average CPU ~12.7% in this run (timings vary). Refinement in the boundary audit took ~0.25–0.75 s only at confirmed changes; uncertainty and rapid overlapping speech remain limitations. Debug/Release builds: 0 warnings/errors. No GUI or capture remains active; production preferences were untouched. Continue authorized GitHub main delivery, preserving exclusions for models, binaries, audio, logs and artifacts.

## Previous update — TinyASR speaker labels (2026-12-29)

- User requested visible speaker changes and who speaks when. Added optional local trained CAM++ voice embeddings through official NuGet `org.k2fsa.sherpa.onnx` 2.0.4. Existing ASR engines and legacy Vosk/OpenAI speaker modes remain available. No cloud/Python introduced.
- `Tools/Setup-SpeakerModel.ps1` installs/checksums the 29.6 MB voice model and pinned upstream license under ignored `Models/Speakers`; they copy to output. Installed and verified on this machine. Runtime constructor verifies model hash before native loading. NuGet restores binaries; never commit models/binaries/audio/logs/artifacts.
- Default-on `Detect speakers locally` and saved threshold 0.40 (range 0.20–0.80). Two-second rolling voice windows, one-second hops, at least 1.2 s of VAD speech, two-window confirmation, returning-voice matches and up to eight session-only IDs. Unknown/provisional voice = Speaker ?. Numbers reset on Start; Clear retains voice identity and suppresses old words.
- Native word times are retained in `TinyAsrUpdate.Words`; Auto adds the actual input offset for every restarted utterance. `SpeakerTranscript` aligns words/turns and applies late labels without duplicating text. `MainWindow.TinySpeakers.cs` renders colored speaker rows and audio start/end times relative to Start, exported by existing Save transcript. Option/threshold disabled during capture, saved with existing preferences. Optional speaker failure logs/reports and keeps ASR functional. Models/language thresholds/decoding and six-second queue policy are unchanged.
- Implemented `Tests/SpeakersSmoke` and expanded isolated `SettingsSmoke`. Final paced native check: 41.58 s EN voice A → EN voice B → RU → UK → A, 10 ms input, IDs 1→2→3→4→1, full drain, all languages, no lost/duplicated repeated phrase. Final text identical with/without speakers. Final CPU 13.3% vs 12.8%, first text 4.532 vs 4.555 s (includes 1.2 s leading silence); enabled runs ranged 12.9–14.1% CPU, so do not claim a latency improvement. WPF row/header/time export/Clear and saved controls passed. Corrupt-model and optional-speaker-failure fallback checks passed. Debug/Release builds: 0 warnings/errors; voice model/license present in Release output. No external capture was used by these tests.
- Limitations: anonymous rolling voice matching, labels refined after a few seconds, approximate boundaries, short/noisy/overlapping speech and similar voices may split/merge. Not name identification or overlap separation. Cross-language same-person accuracy is unestablished. Detailed setup/design/reproduction: `Docs/TinyASR-speakers.md`.
- User settings remain Auto/Fast/2 ASR threads; adding missing preference keys defaults speakers on. Continue authorized GitHub main delivery after final verification, preserving exclusions.
- Final regressions passed: DiagnosticsSmoke (real six-second queue bound, persisted heartbeat and recovery after injected worker stall), Auto edge checks (short Stop flush, large packet, callback ordering/no duplication, repeated Finish, 49.14 s continuous input across three utterances). Test windows are closed, no capture is active, and production preference files were not modified by tests.

## Previous update — stalled recognition and retained diagnostics (2026-12-29)

- User reported recognition stuck in the last run and requested inspecting existing logs, then keeping bounded diagnostic history after exit. Existing `Logs/livecaptioner-20261229-004634.log` was available: TinyASR queue-overload guard fired at 00:48:12, services stopped, app closed at 00:48:32. This was a reported overload stop; the old log cannot prove its exact queue-limit trigger or a native hang.
- Found the additional 128-packet channel cap: with 10 ms capture packets it holds only 1.28 s although the message claimed over 6 s. Replaced it with `PcmAudioQueue`, bounded by the actual 96,000 PCM16 samples (6 s at 16 kHz), without silent drops. Models, decoding and Auto language thresholds are unchanged.
- New five-second independent TinyASR heartbeat records received/processed samples and packets, actual queued duration, input/processing/text ages, native stage/age, latest packet duration and RMS. Logs slow calls, capture termination, worker lifecycle and unhandled exceptions. No new audio/subtitle-text recording. Status reports backlog/recovery; the overload message remains in the TinyASR panel after stop.
- `RetainedLogWriter`: session/PID/GUID names, immediate append/close, 2 MiB rotation, up to 7 days / 30 files / 20 MiB with active-segment growth reserved. Cleanup only app-named top-level log files, on startup/rotation/every 5 min of logging/exit; no cleanup process survives shutdown. Locked files are best effort. Root `Logs` with LocalAppData fallback. New `Open logs` Settings button opens the active path. File logging precedes asynchronous bounded console mirroring so console selection cannot block recognition.
- New `Tests/DiagnosticsSmoke` verifies duration/packet accounting for 1/10/100 ms frames, genuine overflow and stop, retention/rotation/count/size/age/other-file preservation, prior-session persistence and native recovery after an injected 1.8 s worker delay with paced 10 ms packets. Details and commands: `Docs/Diagnostics.md`.
- Verification passed on this computer: all DiagnosticsSmoke assertions including persisted heartbeat; existing manual EN/RU/UK service checks, finalization on Stop, failed-load recovery, empty session and repeated Stop. Debug and Release builds succeeded with 0 warnings/errors. No test capture or GUI remains running; tests fed ignored local speech fixtures directly. Existing incident log remains local and available after retention cleanup.
- Preserve existing Auto/Fast/2-thread user preferences and all engines. Keep logs/models/binaries/raw test audio/generated artifacts ignored. Continue the authorized GitHub main delivery after successful verification.

## Previous update — lower Auto caption latency (2026-12-28)

- User requested faster subtitle appearance without noticeable quality loss. Added immediate per-update delivery from `TinyAsrAutoSession` during buffered replay; `TinyAsrRecognitionService` consumes the callback once and does not publish the returned batch a second time. Manual recognition still uses the existing batch publication path.
- Added early language probes from 1.2 s. Before the normal 2.4 s boundary, two consecutive matching scores >=0.75 with 0.4 s of fresh audio are required. Otherwise the existing 2.4 s / 0.65 and uncertainty wait remain. Early evidence resets between utterances; no assumption that the previous language continues.
- Models/native runtime/beam/lowCpu/audio/finalization are unchanged. No new UI setting or model download.
- Captured matched baseline before product edits (revision `a157926`), then tested final variant: live first text EN 3.695→3.358 s, RU 3.151→2.886 s, UK 2.359→1.791 s; mean 3.068→2.678 s (~12.7% improvement), CPU ~9.4% in both runs. Timings exclude model load and include silence inside each clip.
- Expanded FLEURS corpus to 10 validation rows/language: 30 clips, 288.92 s, 528 tokens. All 30 final transcripts AND language-event sequences matched baseline exactly. Both had 72 word errors (13.64% WER), one wrong initial language and two wrong-language events. This does not establish quality on all future recordings.
- Short Stop/large-packet/repeated-Finish check now verifies callback events equal collected events with no loss/reordering/duplication; 49.14 s continuous-input check passed. Debug/Release builds: 0 warnings/errors. Real WPF + WASAPI English caption display also checked.
- Added `Tests/TinyAsrBench/LatencyChecks.cs` and `--latency-audit` / `--latency-live` result labels; raw JSON/audio stay under ignored `Tests/Artifacts`. Expanded `--lid` diagnostic prefixes to 0.8/1.2/1.6/2.0/2.4/4.0/full.
- Full measurements, limitations and reproduction: `Docs/TinyASR-latency.md`. User settings remain Auto/Fast/2 threads. Test window was subsequently closed and capture stopped; no recording remains active.
- Save this context and continue the authorized GitHub `main` delivery, excluding models, binaries, raw test audio and generated artifacts.

## Previous update — automatic TinyASR language detection (2026-12-28)

- User requested automatic English/Russian/Ukrainian identification to avoid manual switching. Implemented `auto` using the existing native library's TinyLID C API, plus the pinned/checksummed `tinylid.bin.gz` model. `Tools/Setup-TinyAsr.ps1` now installs it; `.csproj` copies the installed `.bin` into output. Models/binaries/test recordings remain ignored.
- New `TinyLidDetector` binds load/VAD/detect/thread/free functions. It restricts candidates to `en,ru,uk`, extracts speech using Silero VAD and returns no language for silence. No Python/cloud provider.
- `TinyAsrAutoSession` buffers the opening, identifies a language, then replays the buffered audio into ASR. Attempts at ~2.4 s, extends uncertain results (<0.65) up to ~6 s, handles short final phrases at Stop. Re-detects after native end-of-turn or VAD pauses and at ~20 s for long input. Pending buffers/queues are bounded. Not arbitrary word-level code switching.
- `TinyAsrSession.LoadForAuto` defers language-session creation, `Restart` reuses loaded weights after Finish, `UtteranceEnded` exposes native EOU without changing manual output. Recognition service selects auto/manual ownership on its existing single worker; Stop/cancel/free behavior stays on that worker.
- `TinyAsrUpdate` has a `language` event and confidence; UI updates only the indicator, never the saved ComboBox. New installations default to `auto`; old saved explicit choices remain valid. Auto/Fast/2 threads is now selected and saved on this computer via the UI. Capture is stopped.
- Setup skips overwriting an identical already-loaded DLL, so rerunning it can add TinyLID while the runtime is loaded. Source revision/C API version remain unchanged.
- Validated nine FLEURS clips: all correct initial auto languages; both EN→RU→UK and UK→RU→EN in one session with retained phrase starts/ends. Auto nine-clip run: 88.26 s audio / 28.99 s processing. Live 33.24 s mixed stream: first text 3.73 s, ~9.24% average CPU, no growing queue. Ten seconds silence emits nothing. Scores/timings are small-set checks, not broad accuracy guarantees.
- Actual Release WPF + Windows loopback test displayed all three languages in a single Start and detected Ukrainian last. Manual EN/RU/UK service checks and settings suite passed. Debug/Release builds: 0 warnings/errors. Details/commands: `Docs/TinyASR-auto-language.md`.
- Additional edge checks passed: 2.2-second final buffer flushed on Stop, large capture packet, repeated Finish without duplication, and 49.14 seconds of continuous input across automatic utterance boundaries.
- Preserve manual language modes and all existing engines. Keep local settings and all downloaded/generated runtime/test artifacts out of Git. Continue the authorized `main` GitHub delivery workflow after verification.

## Previous update — defaults and saved preferences (2026-12-28)

- User requested making TinyASR the default and retaining language/settings between launches. New installations start with TinyASR, English, Fast, 2 threads and Windows system audio; a saved explicit engine choice overrides the first-launch default.
- `Podcast / Video` now selects TinyASR and does not force English. Other engine options and the other presets remain available.
- `Services/Settings/UserSettingsStore.cs` loads/saves JSON at `%LOCALAPPDATA%/LiveCaptioner/settings.json`. It writes a complete temporary file and renames it into place; failed serialization leaves the old file intact. The settings file lives outside Git.
- `MainWindow.Settings.cs` explicitly lists preference controls. Saves happen 500 ms after changes and on close. Stored: language, engine, source, profile, Whisper model/chunks, TinyASR mode/threads, Vosk/OpenAI parameters, Always on top, advanced Vosk panel expansion. No credentials/transcripts/model data are serialized.
- Startup restores the profile selection, applies its defaults, then restores manual overrides with selection callbacks suppressed. Do not call `ApplySelectedProfile` again after restoration, or saved engine/source/values will be lost.
- Unknown selection keys are ignored, finite numeric values constrained to the control range, null dictionaries tolerated, malformed/oversize/unreadable JSON logged and replaced by safe in-memory defaults. Read/write errors do not crash startup or shutdown.
- Debug and Release builds passed with 0 warnings/errors. `Tests/SettingsSmoke` passed default selection, autosave, restore of UK/Balanced/4 threads/microphone/gain/toggles, profile overrides, immediate close flush, another engine plus Russian, invalid/null JSON, invalid choices/ranges and failed-save preservation. It uses an injected store under ignored `Tests/Artifacts`, leaving production preferences untouched.
- Actual Release UI restart also verified: selected Ukrainian + Balanced, closed, relaunched, observed TinyASR/UK/Balanced restored. Test selections were then returned to the previously used English/Fast/2 threads; live user preferences now exist in LocalAppData. The test window was closed for the final Release rebuild; no audio capture remains active.
- Documentation: `Docs/User-settings.md`; run `dotnet run --project Tests/SettingsSmoke/SettingsSmoke.csproj -p:RestoreFallbackFolders=`. Continue excluding local settings, models, binaries, toolchains and generated test artifacts from Git.

## Previous update — TinyASR (2026-12-28)

- Delivery: user explicitly requested saving context and pushing this TinyASR update to `https://github.com/dmitriy7777/LiveCaptioner`, branch `main`. Commit source, UI, setup/test scripts, notices and validation documentation only. Never add downloaded models, native/generated binaries, Rust toolchains, test audio, raw benchmark artifacts or logs; `.gitignore` covers their local directories. On another computer, recreate the runtime/models with `Tools/Setup-TinyAsr.ps1`.
- Final verification: Debug and Release builds succeeded with 0 warnings/errors, the Release executable launched, and expected runtime/model/license files were present in Release output. The completed validation report is retained in `Docs/TinyASR-validation.md`.
- User requested adding local TinyASR for English, Russian and Ukrainian, preserving existing engines and testing on this computer.
- Added `TinyASR local - EN / RU / UK` after the existing engine items; the existing default profile/engine is unchanged.
- Real native C API v10 integration, not a stub: `Services/Speech/TinyAsrSession.cs` owns model/session, UTF-8 interop and incremental events; `TinyAsrRecognitionService.cs` owns the background worker and bounded PCM queue.
- `Tools/Setup-TinyAsr.ps1` pins upstream `dkaraush/tinyasr` at `39021c5372df3d311c9968583c60331e03ab097b`. Local Windows GNU Rust toolchain is under ignored `Tools/toolchains`; no PATH change or Python. The GNU self-contained linker builds a 64-bit DLL without Visual C++ tools.
- Runtime: ignored `Tools/tinyasr/tinyasr.dll`. Weights: ignored `Models/TinyASR/en-ru-uk.tzf` and `silero_vad.onnx`. DLL/model/license files copy to build/publish output. Preserve `THIRD_PARTY_NOTICES.md` and upstream license.
- TinyASR requires an explicit `en`, `ru` or `uk`. Auto is intentionally blocked, not silently mapped to English. One session is not multilingual code-switching. No new diarization claims.
- Fast = beam 1; Balanced = beam 4; both enable upstream low-CPU mode. Default TinyASR settings: Fast and 2 threads, based on source-laptop measurements.
- Audio remains local, at 16 kHz mono. Existing realtime capture defaults to 24 kHz for OpenAI; the new optional sample-rate argument preserves that default.
- Stop drains/finalizes TinyASR off the UI thread before detaching handlers. Error/close paths cancel and let the owner thread free native state. Backlog is limited to six seconds, with an explicit error instead of dropped audio.
- Native tests: 9 Google FLEURS validation recordings, 88.26 s total; Fast/2 threads RTF 0.342, Balanced/2 threads 0.394. Small-set normalized WER 14.97% / 14.37%, not a general accuracy claim. Real-time replay on one clip/language: first text 0.88–1.46 s, average CPU 8.5–13.7% of four logical processors. Two threads beat one in the compared clips.
- Service checks cover EN/RU/UK, PCM conversion, partial/final output, Stop without artificial silence, failed model load, unsupported Auto and repeat Stop/start. End-to-end WPF + actual WASAPI loopback playback passed in all three languages.
- Reproducible fixtures/scripts: `Tests/Get-TinyAsrSamples.ps1`, `Tests/TinyAsrBench`. Raw recordings/results are ignored under `Tests/Artifacts`. Full human-readable report: `Docs/TinyASR-validation.md`.
- Build via `dotnet build ... -c Release`. If this machine's stale DevExpress NuGet fallback setting fails restore, use `dotnet restore -p:RestoreFallbackFolders=`; do not modify global user NuGet settings.
- Keep all pre-existing engines. Sherpa remains an independent stub and is not required by TinyASR. Older sections below describe pre-TinyASR behavior and model inventory.

## Project

Path:

```text
C:\Projects\LiveCaptioner
```

App type:

- WPF desktop app.
- .NET 8.
- Local live captions from microphone or Windows system audio.

Primary goal:

- Fast, readable live captions for meetings/interviews/browser/system audio.
- User prefers low latency over perfect recognition.
- Current best cloud mode is `OpenAI cloud - fast` with Windows system audio and language `en`.
- Current best local/offline mode is `Vosk local` with system audio.
- `OpenAI cloud - fast` uses OpenAI Realtime WebSocket transcription and is much lower latency than chunked OpenAI transcription.

## Current Build State

Last verified command:

```powershell
dotnet build C:\Projects\LiveCaptioner\LiveCaptioner.csproj
```

Result:

- Build succeeds.
- 0 warnings.
- 0 errors.

## Current NuGet Packages

From `LiveCaptioner.csproj`:

- `NAudio` `2.3.0`
- `System.Speech` `10.0.9`
- `Vosk` `0.3.38`
- `Whisper.net` `1.9.1`
- `Whisper.net.Runtime` `1.9.1`

No OpenAI SDK package is used. OpenAI chunked transcription is implemented with `HttpClient`; OpenAI realtime transcription is implemented with `ClientWebSocket`.
No Sherpa-ONNX NuGet package was available as `SherpaOnnx`.

## Current Models

Models folder:

```text
C:\Projects\LiveCaptioner\Models
```

Known local models on the source machine:

```text
ggml-base.bin
ggml-small.bin
vosk-model-en-us-0.22
```

Whisper expected files:

```text
C:\Projects\LiveCaptioner\Models\ggml-base.bin
C:\Projects\LiveCaptioner\Models\ggml-small.bin
```

Vosk supports both short and original folder names:

```text
C:\Projects\LiveCaptioner\Models\vosk-model-en
C:\Projects\LiveCaptioner\Models\vosk-model-en-us-0.22
```

Vosk download page:

```text
https://alphacephei.com/vosk/models
```

Recommended English Vosk model:

```text
vosk-model-en-us-0.22
```

## Current Features

Implemented and kept:

- Microphone capture.
- Windows system audio capture via WASAPI loopback.
- Audio level indicator.
- Whisper recognition:
  - `Whisper balanced`
  - `Whisper fast / raw`
- Vosk recognition:
  - microphone
  - system audio
  - original Vosk model folder-name detection
  - partial live text
  - interview vocabulary mode
  - system audio gain
  - system audio noise gate
  - sentence formatting
  - speaker split by Vosk `spk` voice vectors when `vosk-model-spk-0.4` is available
  - optional new paragraph after long silence, without changing the speaker label
- Windows Speech Recognition engine.
- OpenAI cloud engine:
  - `OpenAI cloud - fast`: realtime WebSocket session using `gpt-realtime-2` with input transcription model `gpt-realtime-whisper`
  - `OpenAI diarize - slower`: chunked `gpt-4o-transcribe-diarize`
  - optional experimental local speaker split in realtime mode through pitch/timbre voiceprints
  - requires `OPENAI_API_KEY`
- Sherpa-ONNX engine is selectable but currently waits for a native/helper bridge at `Tools\sherpa-onnx\sherpa-onnx.exe`.
- Always-on-top checkbox.
- Save transcript to `.txt`.

## Important Current UI Settings

Recommended OpenAI realtime system-audio test settings:

- `Profile`: `Podcast / Video`
- `Source`: `Windows system audio`
- `Language`: `en`
- `Recognition engine`: `OpenAI cloud - fast`
- `Split speakers locally by voice`: enabled only when testing experimental speaker split
- Use `OpenAI cloud - fast` for low-latency English monologues and videos.
- Use `OpenAI diarize - slower` only when official chunked speaker labels are more important than latency.

Recommended Vosk system-audio test settings:

- `Источник звука`: `Системный звук Windows`
- `Язык`: `en`
- `Движок распознавания`: `Vosk local`
- `Vosk fast live text`: enabled
- `Vosk interview vocabulary`: enabled
- `Vosk system audio gain`: start around `1.60x`
- `Vosk system noise gate`: enabled
- `Split speakers by voice`: enabled when the Vosk speaker model is available
- `New paragraph after long silence`: optional; do not use pauses to invent speakers
- `Vosk sentence formatting`: enabled

Recommended Whisper test settings:

- `Движок распознавания`: `Whisper balanced`
- `Модель Whisper`: `base` for speed, `small` for accuracy
- `Длина аудио-куска`: `3 сек.`

## Architecture Notes

Current service structure:

- `Services/Audio/IAudioCapture.cs`
- `Services/Audio/MicrophoneAudioCapture.cs`
- `Services/Audio/SystemAudioCapture.cs`
- `Services/Audio/AudioMath.cs`
- `Services/Audio/Pcm16kMonoConverter.cs`
- `Services/Audio/PcmMonoConverter.cs`
- `Services/Audio/RealtimePcmAudioCapture.cs`
- `Services/Speech/WhisperModelManager.cs`
- `Services/Speech/LocalSpeakerDiarizer.cs`
- `Services/Speech/OpenAIRealtimeTranscriptionService.cs`
- `Services/Speech/OpenAITranscriptionService.cs`
- `Services/Speech/OpenAITranscriptionResult.cs`
- `Services/Speech/SherpaOnnxSpeechRecognitionService.cs`
- `Services/Speech/WindowsSpeechRecognitionService.cs`
- `Services/Speech/VoskSpeechRecognitionService.cs`
- `Services/Speech/VoskRecognitionOptions.cs`
- `Services/Speech/VoskAudioSource.cs`
- `Models/AudioChunk.cs`

`MainWindow.xaml.cs` still orchestrates the UI and engine switching.

## Vosk Implementation Notes

`VoskSpeechRecognitionService`:

- Opens microphone through `WaveInEvent`.
- Opens system audio through `WasapiLoopbackCapture`.
- Converts system audio to `16 kHz mono PCM` using `Pcm16kMonoConverter`.
- Feeds PCM directly to `VoskRecognizer`.
- Emits:
  - final text through `TextRecognized`
  - partial text through `PartialTextRecognized`
  - level through `AudioLevelChanged`

Partial text updates the current caption line instead of appending repeated chunks.

## Caption Behavior

Current Vosk caption behavior:

- A single active paragraph grows while speech continues.
- Partial Vosk text updates the active line.
- Final Vosk text is appended to the active paragraph.
- Sentence formatting capitalizes and adds basic punctuation.
- Pause-based speaker changes were removed. Long silence can optionally start a new paragraph, but never changes `Speaker N`.

## OpenAI Implementation Notes

`OpenAIRealtimeTranscriptionService`:

- Used by `OpenAI cloud - fast`.
- Opens `wss://api.openai.com/v1/realtime?model=gpt-realtime-2`.
- Sends `session.update` with:
  - `session.type = realtime`
  - `session.output_modalities = ["text"]`
  - `audio.input.format = { type = audio/pcm, rate = 24000 }`
  - `audio.input.transcription.model = gpt-realtime-whisper`
  - language from the UI, usually `en`
- Accepts `conversation.item.input_audio_transcription.delta` and `conversation.item.input_audio_transcription.completed`.
- `RealtimePcmAudioCapture` sends `24 kHz mono PCM16` chunks from microphone or WASAPI loopback system audio.
- This mode is the current preferred OpenAI mode for low-latency captions.

`LocalSpeakerDiarizer`:

- Used only by OpenAI realtime when `Split speakers locally by voice` is enabled.
- It is experimental and local; OpenAI realtime is not returning speaker labels here.
- It estimates voiceprints from pitch, zero-crossing rate, voice-band energies, and spectral tilt/band-ratio features.
- It avoids pause-based speaker switching.
- It requires stable voiceprint evidence before creating or switching speakers.
- It can distinguish male/female voices better than similar male/male voices.
- When a late speaker switch is confirmed, `MainWindow.xaml.cs` trims the old active partial caption and moves current partial text to the new speaker block.

`OpenAITranscriptionService`:

- Uses `HttpClient`.
- Reads `OPENAI_API_KEY` from the environment.
- Calls `https://api.openai.com/v1/audio/transcriptions`.
- Uses `response_format=json` for `gpt-4o-mini-transcribe` if chunked non-diarized fallback is used.
- Uses `response_format=diarized_json` and `chunking_strategy=auto` for `gpt-4o-transcribe-diarize`.
- `OpenAI diarize - slower` is chunk-based, so speaker IDs may not stay perfectly stable across chunks and latency is higher.

## Sherpa-ONNX Implementation Notes

`SherpaOnnxSpeechRecognitionService` is a boundary/stub.

- Expected runtime bridge: `Tools\sherpa-onnx\sherpa-onnx.exe`.
- Do not fake recognition through Vosk here.
- Next useful step is adding a native/C# bridge or helper process based on official sherpa-onnx C#/C++ examples and local ONNX models.

Important limitation:

- This is not real diarization.
- It does not identify actual people by voice.

## Things Tried And Reverted

These were intentionally removed:

- `Pyannote delayed`
  - Required Python/HuggingFace/token/model setup.
  - Introduced unwanted delay.
  - User explicitly rejected this direction.
- `Local voice heuristic`
  - Earlier rough pitch/timbre attempt was not useful enough.
  - Current version has been reintroduced as `LocalSpeakerDiarizer` for OpenAI realtime and is still experimental.
  - Do not replace the realtime transcription path with slow chunked diarization unless the user explicitly accepts the latency tradeoff.

Do not reintroduce Pyannote/Python delayed diarization unless the user explicitly asks.

## Current README

`README.md` was rewritten to match the current state.

It includes:

- Features.
- Requirements.
- NuGet package list.
- Model locations.
- Vosk model download guidance.
- Recommended settings.
- Notes about speaker turns and limitations.

## User Preferences For This Project

- Russian conversation is fine.
- The app is for practical interview/meeting support.
- User prefers low latency and usable text over perfect academic diarization.
- OpenAI API is now an accepted workflow for cloud mode, but local/offline options should remain.
- Keep the app local where possible, but do not remove the working OpenAI realtime path.
- Avoid speaker diarization approaches that add large delays or setup complexity.

## Good Next Steps

Potential improvements that fit the current direction:

- Improve Vosk sentence formatting.
- Add speaker-vector diagnostics: last `spk` availability, best match score, selected speaker.
- Add manual speaker names/correction.
- Add a clear transcript export format.
- Add user-editable interview vocabulary file.
- Add profiles/presets for:
  - interview
  - YouTube/browser
  - meeting/system audio
- Improve UI text encoding if Russian labels appear garbled on another machine.

