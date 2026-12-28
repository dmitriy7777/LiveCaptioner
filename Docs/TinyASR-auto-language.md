# TinyASR automatic English / Russian / Ukrainian

Implemented and validated on the source Windows laptop on 2026-12-28.

Latency was subsequently reduced without changing model/decoder presets. The matched before/after measurements and expanded quality check are in [TinyASR latency](TinyASR-latency.md); the initial nine-clip and 3.73-second figures below describe the original auto integration.

Select `TinyASR local - EN / RU / UK` and language `auto`. TinyLID identifies English, Russian or Ukrainian locally; the app creates an utterance recognizer with the identified language. All existing explicit-language modes and other engines remain available. Newly created preferences default to Auto/Fast/two threads. Existing manual preferences are not silently migrated; Auto is enabled and saved on the source computer following its UI test.

## Runtime and installation

TinyLID is already part of the pinned TinyASR C API v10 library. The extra model is `Models/TinyASR/tinylid.bin`, 4,443,098 bytes unpacked, approximately 4 MB compressed. The setup script downloads it from the pinned upstream source, verifies its SHA-256 and expands it alongside the ASR model and Silero VAD:

```powershell
.\Tools\Setup-TinyAsr.ps1
dotnet build LiveCaptioner.csproj -c Release
```

The model is copied into build/publish output when installed. Missing TinyLID blocks Auto with a setup message; explicit language modes can still run with their original models. No Python, API key, cloud audio upload or GPU is involved. Models, compiled binaries, toolchain, raw test audio and generated results remain outside Git.

## Streaming behavior

- Language candidates are restricted to `en,ru,uk`. Silero VAD excludes silence from identification. Silence does not select an arbitrary language or emit captions.
- At the start of an utterance the app buffers audio, probing from about 1.2 seconds. Before 2.4 seconds it requires two consecutive matching results with confidence at least 0.75, separated by 0.4 seconds of new input. Otherwise the original 2.4-second / 0.65 policy remains; uncertain input collects more audio up to about six seconds. A short finished phrase is handled at its endpoint/Stop instead of discarded for not reaching the normal detection deadline.
- Buffered opening audio is then fed into ASR. Ready partial words are delivered immediately during replay, rather than held until the whole buffer has been processed. Identification does not consume the beginning without transcribing it. A single loaded ASR model is reused while native per-language sessions change.
- A new utterance is identified after an ASR end-of-turn indication or a VAD pause. Long uninterrupted input is also split for re-identification after about 20 seconds. Already decoded speech is not used as pre-roll at these forced boundaries.
- The TinyASR panel displays the detected language and confidence, including an indication for short/uncertain phrases. Detection does not change the Language ComboBox, so the saved preference stays `auto`.
- Existing worker ownership, six-second capture-queue limit and finalization at Stop are retained. Pending identification audio is bounded; speech that cannot be identified does not grow an unlimited buffer.

This is utterance-level switching, not recognition of arbitrary mixed-language words within the same uninterrupted sentence. Initial text takes longer than an explicit-language mode because identification needs speech first. Very short phrases, similar Russian/Ukrainian words, unsupported languages and overlapping speakers can be misidentified. Confidence is the model's candidate score, not a guarantee of correctness. ASR can still make transcription errors after a correct language decision.

## Checks on this laptop

Hardware: i7-4510U, 2 physical / 4 logical CPU cores, about 16 GB RAM. CPU inference, Fast mode, two threads.

- TinyLID identified all nine full FLEURS clips correctly, and all nine at a four-second prefix (where available). One Russian clip was initially classified incorrectly at 2.4 seconds with a low score; collecting four seconds corrected it. This motivated waiting for more input on uncertain openings.
- Auto recognition selected the correct initial language on all nine clips (88.26 seconds total). Native processing used 28.99 seconds, RTF 0.328 in this run. Timings exclude loading and should not be generalized to other recordings or compared as a controlled accuracy/speed improvement over prior runs.
- One session switched `en → ru → uk`; another switched `uk → ru → en`. Assertions checked the expected transitions and retained beginnings/endings of each language's phrases. No manual language changes or Stop/Start were used between clips.
- A live-paced 33.24-second mixed-language stream completed in 33.27 seconds. First nonempty caption appeared at **3.73 seconds**. Average benchmark-process CPU was **9.24% of all four logical processors**; peak benchmark working set was about **135 MB**, including the .NET host. This is not the complete WPF process memory measurement.
- The normal Release UI was tested through actual Windows playback → WASAPI loopback → PCM conversion → Auto worker → displayed captions. The same running window showed English, Russian and Ukrainian text, then Ukrainian as the last detected language. Stop completed and released the model. Auto/Fast/two threads were confirmed in the user's saved settings afterwards.
- Ten seconds of silence generated no language/captions. Existing explicit EN/RU/UK service checks and the settings suite passed, including persisted Auto. Debug and Release builds passed with 0 warnings/errors.
- A 2.2-second buffered final phrase produced text at Stop before the normal identification deadline. A larger input packet and repeated Finish were handled without duplicate final output. A 49.14-second continuous input continued across three automatically identified English utterances.

The nine-clip corpus is a small functional check, not an independent accuracy benchmark. Raw audio/results are ignored under `Tests/Artifacts`.

## Reproduce

```powershell
.\Tests\Get-TinyAsrSamples.ps1 -Count 3
dotnet build Tests\TinyAsrBench\TinyAsrBench.csproj -p:RestoreFallbackFolders=
dotnet Tests\TinyAsrBench\bin\Debug\net8.0-windows\TinyAsrBench.dll --lid C:\Projects\LiveCaptioner Tests\Artifacts\fleurs\samples.json
dotnet Tests\TinyAsrBench\bin\Debug\net8.0-windows\TinyAsrBench.dll --auto-check C:\Projects\LiveCaptioner Tests\Artifacts\fleurs\samples.json
dotnet Tests\TinyAsrBench\bin\Debug\net8.0-windows\TinyAsrBench.dll --auto-live C:\Projects\LiveCaptioner Tests\Artifacts\fleurs\samples.json
dotnet Tests\TinyAsrBench\bin\Debug\net8.0-windows\TinyAsrBench.dll --auto-edges C:\Projects\LiveCaptioner Tests\Artifacts\fleurs\samples.json
dotnet Tests\TinyAsrBench\bin\Debug\net8.0-windows\TinyAsrBench.dll --make-mixed C:\Projects\LiveCaptioner Tests\Artifacts\fleurs\samples.json
```

The last command writes an ignored mixed-language WAV for reproducing the system-audio UI check. Source of speech fixtures: [Google FLEURS](https://huggingface.co/datasets/google/fleurs), validation split, first three rows in English, Russian and Ukrainian; no private recordings are needed.
