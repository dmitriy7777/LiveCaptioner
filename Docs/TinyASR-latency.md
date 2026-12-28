# TinyASR Auto latency improvement

Measured on the source i7-4510U laptop, 2026-12-28. Fast mode, two CPU threads, the same local TinyASR/TinyLID models and native runtime before and after the change. Baseline product revision: `a157926740dfee2be2216fbdbff6253dee633000`.

## Change

Ready partial text is now sent to the application while the buffered opening is being replayed into ASR. Previously all updates from that replay were returned together after its last block, adding presentation delay. The callback and collected event list preserve the same event order, and the service consumes each update once.

Auto also probes language earlier, starting at about 1.2 seconds of buffered input. An early decision requires **two consecutive matching candidates**, each scoring at least **0.75**, with 0.4 seconds of fresh audio between probes. Contradictory/weak openings retain the original 2.4-second / 0.65 threshold and longer uncertainty wait. Each new utterance resets the early evidence; the previous language is not assumed to be correct for the next phrase.

Models, beam width, low-CPU setting, audio samples, finalization, bounded queue and manual language modes are unchanged. No new user setting or model download is needed.

## Matched live-paced comparison

The same English, Russian and Ukrainian clips were fed in sequence at wall-clock speed, with two seconds of silence between them, through `TinyAsrRecognitionService`. Each measurement is time from the start of that language's clip until the first nonempty partial/final text event. It includes initial silence inside the clip and computation; model loading is excluded. This measures the recognition service's delivery to the UI, not a screen-render timestamp.

| Language | Before | After | Reduction |
|---|---:|---:|---:|
| English | 3.70 s | 3.36 s | 9.1% |
| Russian | 3.15 s | 2.89 s | 8.4% |
| Ukrainian | 2.36 s | 1.79 s | 24.1% |
| Mean of the three clips | 3.07 s | 2.68 s | 12.7% |

Average benchmark-process CPU was about 9.4% of four logical processors in both runs. Exact gains vary with speech onset, language confidence, CPU load and recording. Ambiguous openings intentionally keep their longer wait; this is not a promise of sub-second captions.

## Quality and functional verification

The comparison corpus was expanded to the first ten FLEURS validation rows for each of `en_us`, `ru_ru`, `uk_ua`: **30 clips, 288.92 seconds, 528 normalized reference tokens**. Baseline results were collected before modifying product code; the final variant used the same input files and Fast/two-thread settings.

- Final transcripts matched exactly on **30/30** clips.
- Detected-language event sequences matched on **30/30** clips.
- Both runs had **72 normalized word errors / 528 tokens = 13.64% WER**.
- Both had one incorrect initial language decision and two wrong-language events overall. Those pre-existing errors were not fixed by this latency change.
- The short buffered-phrase/Stop test verifies callback delivery equals the collected event list, with no lost, reordered or duplicated events. Repeated Finish and a 49.14-second input across utterance boundaries passed.
- Debug and Release builds succeeded with 0 warnings and 0 errors.
- The Release assembly was opened in a real WPF window and checked through Windows output → WASAPI loopback → Auto → displayed English text. Settings stayed Auto/Fast/two threads.

WER normalization lowercases text, ignores punctuation/case, preserves internal apostrophes and uses word-level edit distance. Spelling conventions can still count as errors. The exact-match result is evidence for this small clean-speech corpus, not a guarantee on unseen speech, noise, overlapping speakers or very short Russian/Ukrainian phrases.

Early-prefix diagnostics also found that a Russian example could be mislabeled Ukrainian at 2.0–2.4 seconds with a score around 0.87. This is why a single short-window score is not sufficient for the new early path, and why aggressive fixed shortening was not used.

## Reproduce current measurements

```powershell
.\Tests\Get-TinyAsrSamples.ps1 -Count 10
dotnet build Tests\TinyAsrBench\TinyAsrBench.csproj -p:RestoreFallbackFolders=
dotnet Tests\TinyAsrBench\bin\Debug\net8.0-windows\TinyAsrBench.dll --latency-audit C:\Projects\LiveCaptioner Tests\Artifacts\fleurs\samples.json current
dotnet Tests\TinyAsrBench\bin\Debug\net8.0-windows\TinyAsrBench.dll --latency-live C:\Projects\LiveCaptioner Tests\Artifacts\fleurs\samples.json current
dotnet Tests\TinyAsrBench\bin\Debug\net8.0-windows\TinyAsrBench.dll --auto-edges C:\Projects\LiveCaptioner Tests\Artifacts\fleurs\samples.json
```

`LatencyChecks.cs` writes ignored result JSON under `Tests/Artifacts` using the supplied label. The baseline was measured with this test driver before the product changes; reproducing it requires compiling the driver against the baseline product source. Source of test speech: [Google FLEURS](https://huggingface.co/datasets/google/fleurs). Audio, result JSON, models and generated binaries are not committed.
