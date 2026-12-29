# Local TinyASR speaker turns

## User-visible behavior

Enable `Detect speakers locally` in the TinyASR panel (default: on). The voice model is installed on the source laptop. On another computer, run TinyASR setup as usual, then:

```powershell
.\Tools\Setup-SpeakerModel.ps1
dotnet build LiveCaptioner.csproj -c Release -p:RestoreFallbackFolders=
```

Example transcript format:

```text
00:00:02.16 – 00:00:06.76  Speaker 1
When you call someone ...

00:00:09.24 – 00:00:16.04  Speaker 2
Now widely available ...
```

Times describe recognized words relative to Start, including leading silence; they are not wall-clock display times. Speakers have distinct header colors. Returning voices reuse their anonymous IDs, up to eight profiles per session. Numbers reset at Start. Clear keeps voice profiles and removes existing words; saved `.txt` transcripts include the same headers, times and text. Preferences retain the checkbox and threshold.

The default voice-match threshold is 0.40, adjustable from 0.20 to 0.80. Higher values separate more voices but may split one person into multiple IDs; lower values merge more voices. There is no identity database or name recognition. Speaker profiles exist only in memory, and neither embeddings nor new audio recordings are saved. Diagnostic logs contain speaker numbers/times and aggregate processing metrics, not voice vectors.

## Implementation

- `SpeakerEmbeddingModel`: pinned local CAM++ ONNX model, SHA-256 checked before native loading, sherpa-onnx 2.0.4, CPU provider, one inference thread. No cloud service or Python. See [third-party notices](../THIRD_PARTY_NOTICES.md) for sources, licenses and model hash.
- `OnlineSpeakerDiarizer`: rolling two-second voice windows, one-second hops, Silero speech extraction through an independent TinyLID instance. Requires at least 1.2 seconds of detected speech to avoid enrolling an unstable fragment. Silence does not create profiles. Keeps at most eight seconds of processed audio in memory to refine confirmed changes; it does not wait eight seconds before decoding. Every native call remains on the existing recognition worker; callbacks still only enqueue PCM.
- `SpeakerClustering`: normalized embeddings, cosine similarity, conservative centroid adaptation, two consistent windows to confirm a change, provisional unknown labels, and a bounded set of eight anonymous clusters. A pause alone does not create a new speaker.
- `TinyAsrSession` now preserves native word times/join flags. `TinyAsrAutoSession` shifts each restarted utterance's word times by its real offset in the input stream, including discarded leading silence/pre-roll. This keeps timestamps meaningful across Auto language changes and native session restarts. Existing text/decoding/language-selection policy stays the same.
- `SpeakerBoundaryRefiner`: after a confirmed change, compares 1.6-second contexts on both sides of five candidate positions around the initial boundary. Both voice identities must support the direction of the change. Keeps the coarse boundary if evidence is insufficient or refinement fails. This improves placement relative to using the beginning of a mixed two-second window; it does not provide frame-accurate segmentation.
- `SpeakerTranscript`: aligns words with the voice-turn timeline and revises labels retrospectively without copying words. Committed text plus the current partial form the displayed rows. Consecutive words of one speaker stay in one block across pauses and any duration. A real change of speaker starts another block. Confirmation can replace the entire provisional unknown interval while restoring the preceding voice up to the corrected boundary.
- `MainWindow.TinySpeakers.cs`: updates existing WPF rows, exports headers through the existing transcript path and ignores callbacks from obsolete services. Optional model/detection failures are logged and shown; ASR continues. The existing six-second sample-duration queue cap is preserved.

## Practical limits

Speaker labels usually need 2–4 seconds of evidence and can change after the text appears. `Speaker ?` is an unconfirmed or unavailable identity. Boundaries are approximate; this is a rolling voice matcher, not frame-accurate overlap segmentation. One voice may split, or similar voices may merge, especially with very short turns, music/noise, rapid interruptions, language changes, different microphones and simultaneous speakers. It does not separate overlapping audio, identify names or prove who said something.

Existing Vosk and OpenAI speaker modes remain available. TinyASR text recognition still supports Auto EN/RU/UK and explicit languages. The tests below exercise English, Russian and Ukrainian voices; they do not establish same-person accuracy across languages or general diarization accuracy.

## Verification

```powershell
dotnet run --project Tests/SpeakersSmoke/SpeakersSmoke.csproj -p:RestoreFallbackFolders= -- C:\Projects\LiveCaptioner
dotnet run --project Tests/SpeakersSmoke/SpeakersSmoke.csproj -p:RestoreFallbackFolders= -- C:\Projects\LiveCaptioner --without-speakers
dotnet run --project Tests/SettingsSmoke/SettingsSmoke.csproj -p:RestoreFallbackFolders=
dotnet run --project Tests/SpeakersSmoke/SpeakersSmoke.csproj -p:RestoreFallbackFolders= -- C:\Projects\LiveCaptioner --boundary-audit after
```

Uses existing ignored FLEURS fixtures: English 1548 and 1620, Russian 1549, Ukrainian 1526. The latter three are cropped to seven seconds for this stream. The first English recording returns at the end; 1.2-second gaps plus a final 1.5-second tail make 41.58 seconds total. Feed is paced in 10 ms packets. The short fixture check is not a benchmark corpus for diarization error rate.

Checks cover stable/returning voices, provisional unknown and late correction, silence, corrupted-model rejection before native inference, optional speaker failure with working ASR, preserved/absolute word times across Auto restarts, no lost/duplicated repeated phrase, and complete queue draining. The WPF settings suite also checks colored-row creation/header export/timestamps/Clear behavior and saved controls, using an isolated settings file.

On 2026-12-29, final voice sequence was **1 → 2 → 3 → 4 → 1**, all 41.58 seconds were processed, and the final recognized text was identical with/without speaker detection. Matched runs: 13.3% versus 12.8% average CPU; first text at 4.532 versus 4.555 seconds, including 1.2 seconds of leading silence. Other speaker-enabled runs ranged from 12.9% to 14.1% CPU; the small timing difference is run-to-run variation, not evidence of faster ASR. No growing queue or overload occurred. Standalone two-second embedding calls took approximately 0.05–0.10 seconds. These measurements exclude WPF rendering and external capture, and do not establish general recognition or diarization accuracy.

Measurements and test outputs are stored locally under ignored `Tests/Artifacts/speakers`; models, binaries, logs and audio fixtures are excluded from Git. The source laptop is the i7-4510U (2 cores / 4 logical processors), CPU inference, Auto/Fast/2 ASR threads plus one speaker inference thread used serially on the same worker. Debug/Release builds succeeded without warnings/errors; the model and license were present in Release output.

## Continuity and boundary correction — 2026-12-29

User feedback identified two issues: multiple consecutive cards for one continuing speaker, and phrase openings assigned to the neighboring voice. Removed the forced 20-second / two-second-gap card splits. Fixed provisional-range replacement: if an uncertain candidate changed before confirmation, the earlier unknown interval could remain behind. Cancellation now restores the whole uncertain interval; confirmation restores the old voice until the refined new boundary.

Added deterministic checks for a 65-second monologue with pauses remaining one row, canceled/confirmed uncertainty, and early/late acoustic boundaries. The WPF test checks that a continuing speaker retains one card across 20 seconds and a long pause, plus export and Clear behavior.

The new boundary audit splices the same two English voices as A→B→A, with 0 / 0.35 / 1.2-second gaps. ASR words/times are decoded and cached separately, so old and new voice matchers assign **exactly the same 140 words**. Comparing committed revision `07ff362` to the correction: wrong-speaker word counts **0/1/0 → 0/0/0**. The short-pause case reproduced an opening word attached to the prior speaker. This is a targeted regression check, not a general diarization error-rate estimate. Cache, comparison helper, raw audio and JSON outputs remain under ignored `Tests/Artifacts/speakers`.

Final verification also passed the paced 41.58-second EN/RU/UK service check: all audio drained, IDs 1→2→3→4→1, text identical to the earlier speaker-off reference, first text ~4.55 s including initial silence and ~12.7% average CPU in this run. Boundary refinement took ~0.25–0.75 s in the targeted audit and runs only at confirmed changes; individual transition updates may take longer than an ordinary streaming update. Timings vary with load. WPF continuity/export/Clear/settings and Debug/Release builds passed; the app's user preference file was untouched.
