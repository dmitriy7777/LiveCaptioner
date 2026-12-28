# TinyASR validation on the source laptop

Date: 2026-12-28. Project: `C:\Projects\LiveCaptioner`.

This report records the original explicit-language integration. Automatic detection was added afterwards; its behavior and separate measurements are documented in [TinyASR auto language](TinyASR-auto-language.md).

## Installed integration

- Upstream: https://github.com/dkaraush/tinyasr, pinned revision `39021c5372df3d311c9968583c60331e03ab097b`, C API 10.
- Model publisher: https://huggingface.co/TelegramMessenger/TinyASR.
- Language pack: `en-ru-uk.tzf.gz`, 33,400,935 download bytes; unpacked `.tzf` 38,257,705 bytes. Silero VAD adds 2,204,103 unpacked bytes.
- Windows x64 DLL built locally using Rust 1.101.0, GNU target, self-contained `rust-lld`, release optimization. The application needs no Python or GPU.
- Fast uses beam 1; Balanced beam 4. Both enable low-CPU mode. One explicit language per session, no automatic language switching.

## Hardware and method

Intel Core i7-4510U (2 physical cores / 4 logical processors), about 16 GB RAM, Windows x64. AVX2 and FMA available. Inference used CPU only; GeForce GT 750M was not used.

Nine real recordings from the public [Google FLEURS dataset](https://huggingface.co/datasets/google/fleurs), validation split: first three rows in each of `en_us`, `ru_ru`, `uk_ua`. IDs: EN 1548/1620/1510, RU 1614/1554/1634, UK 1578/1611/1658. Total speech-file duration: **88.26 seconds**, 167 reference tokens using the benchmark's normalization. Two seconds of synthetic silence are appended to each benchmark clip to exercise endpointing; their processing cost and finalization are included in compute time. They are not included in the 88.26-second denominator.

The benchmark uses the same `TinyAsrSession` adapter as the application and pushes 100 ms blocks of 16 kHz mono floats. RTF is native push/finalization elapsed time divided by the original audio-file duration; lower is faster. Model loading and deliberate real-time pacing sleeps are excluded from RTF. Faster-than-real-time replay measures throughput, not live caption latency. The monotonic clock supplied to TinyASR lets its re-decoding budget adapt to actual execution time.

## Throughput and small-set accuracy

| Mode | Threads | Clips | Compute time | RTF | Normalized word errors |
|---|---:|---:|---:|---:|---:|
| Fast | 2 | 9 | 30.20 s | **0.342** | 25 / 167 = 14.97% |
| Balanced | 2 | 9 | 34.76 s | 0.394 | 24 / 167 = 14.37% |
| Fast | 1 | 3 (one/language) | 14.89 s | 0.547 | 3 / 51 = 5.88% |

The three-clip one-thread run is a different subset and must not be compared against nine-clip WER. The corresponding two-thread three-clip real-time run used 9.64 s compute, RTF 0.354. Windows desktop activity may affect exact timings. Fast/2 threads is the recommended starting setting on this laptop.

WER is computed after lowercasing and splitting on non-letter/non-number separators, with internal apostrophes preserved. Punctuation and case are ignored, but written forms such as `WiFi` versus `Wi-Fi`, abbreviations and numbers can still count as word errors. This is a small smoke-test corpus, **not** a representative accuracy benchmark or a comparison against Vosk/Whisper. Proper names, uncommon words and some inflections were wrong. Balanced improved one word overall and did not fix all such errors.

Peak working set in the benchmark process was about 102–105 MB, including its .NET host. This is not a measurement of total WPF application memory or a guarantee for long sessions.

## Live-paced replay

The first clip of each language was separately fed at 100 ms wall-clock intervals, Fast/2 threads. First-text time is measured from replay start, including initial silence and native decoding, excluding model load; it is not per-word alignment latency.

| Language / clip | File length | Model load | First nonempty text | Average process CPU | Maximum processing lag |
|---|---:|---:|---:|---:|---:|
| English / 1548 | 6.54 s | 474 ms | **1.46 s** | 9.8% | 375 ms |
| Russian / 1614 | 13.68 s | 501 ms | **0.97 s** | 13.7% | 797 ms |
| Ukrainian / 1578 | 7.02 s | 383 ms | **0.88 s** | 8.5% | 375 ms |

CPU is process CPU time divided by wall time and all four logical processors. Maximum processing lag is the largest delay behind a chunk's scheduled arrival, not total caption delay. Finalization after the supplied tail silence took about 119–229 ms. Backlog did not grow continuously on these clips. Long meetings, overlapping speakers and noisy microphones were not benchmarked.

## Application and lifecycle checks

- Debug and Release builds succeeded with 0 warnings and 0 errors; the Release `.exe` was launched successfully. DLL, model files and the upstream license were verified in Release output.
- Real WPF window: selected TinyASR and each of `en`, `ru`, `uk`; all pre-existing engine items remained selectable.
- Played one reference WAV per language through actual Windows output and captured it with WASAPI loopback. Captions appeared in the window in Latin and Cyrillic text. This validates playback → Windows loopback → PCM resampling → background recognition → WPF partial/final display, not merely decoding a file.
- Repeated Start/Stop and switching languages worked. Stop finalized text and restored settings/buttons.
- WPF process working set in the logged system-audio tests was about 160–177 MB immediately after starting TinyASR, falling to about 121–126 MB after Stop. These are snapshots, not a full-session peak bound.
- Separate service checks passed for all three languages, partial/final output, stopping without trailing artificial silence, unsupported `auto`, missing model, restart after failed load, empty session and repeated Stop.
- Microphone capture is wired through the existing capture implementation at 16 kHz; microphone speech quality was not evaluated.
- Existing Vosk/Whisper/OpenAI implementations were retained. Their recognition quality was not re-benchmarked.

## Reproduce

From the project directory:

```powershell
.\Tools\Setup-TinyAsr.ps1
.\Tests\Get-TinyAsrSamples.ps1 -Count 3
dotnet build Tests\TinyAsrBench\TinyAsrBench.csproj -p:RestoreFallbackFolders=
dotnet Tests\TinyAsrBench\bin\Debug\net8.0-windows\TinyAsrBench.dll C:\Projects\LiveCaptioner Tests\Artifacts\fleurs\samples.json Tests\Artifacts\fast-2threads.json 2 1 false
dotnet Tests\TinyAsrBench\bin\Debug\net8.0-windows\TinyAsrBench.dll C:\Projects\LiveCaptioner Tests\Artifacts\fleurs\samples.json Tests\Artifacts\balanced-2threads.json 2 4 false
dotnet Tests\TinyAsrBench\bin\Debug\net8.0-windows\TinyAsrBench.dll --smoke C:\Projects\LiveCaptioner Tests\Artifacts\fleurs\samples.json
```

For paced replay, pass `true` as the last benchmark argument; use a manifest with one sample per language to reproduce the three-clip run. Raw WAVs, reference manifests, transcripts, result JSON, downloaded sources/toolchain and binaries remain local under ignored paths. Commit the adapter, UI changes, setup/test scripts and this report.
