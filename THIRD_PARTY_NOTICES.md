# TinyASR

Upstream: https://github.com/dkaraush/tinyasr

Model publisher: https://huggingface.co/TelegramMessenger/TinyASR

Pinned source revision: `39021c5372df3d311c9968583c60331e03ab097b` (C API version 10).

The TinyASR source declares `GPL-3.0-or-later`; the TelegramMessenger model card identifies the models as GPL-3.0. The original license is retained by setup at `Tools/tinyasr/LICENSE.txt` and copied beside distributed builds as `TinyASR-LICENSE.txt`. Source, toolchain, downloaded model weights and generated binaries are local artifacts excluded from Git.

Speech fixtures downloaded by `Tests/Get-TinyAsrSamples.ps1` are from the public `google/fleurs` validation split (English, Russian, Ukrainian). Dataset metadata and original references are saved in the ignored fixture manifest, and the dataset source is attributed in the benchmark report. These recordings are test data, not application dependencies.
