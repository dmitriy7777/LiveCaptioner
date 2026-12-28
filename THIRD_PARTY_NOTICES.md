# TinyASR

Upstream: https://github.com/dkaraush/tinyasr

Model publisher: https://huggingface.co/TelegramMessenger/TinyASR

Pinned source revision: `39021c5372df3d311c9968583c60331e03ab097b` (C API version 10).

The TinyASR source declares `GPL-3.0-or-later`; the TelegramMessenger model card identifies the models as GPL-3.0. The original license is retained by setup at `Tools/tinyasr/LICENSE.txt` and copied beside distributed builds as `TinyASR-LICENSE.txt`. Source, toolchain, downloaded model weights and generated binaries are local artifacts excluded from Git.

Automatic language identification uses the same upstream library's TinyLID C API and `models/tinylid.bin.gz` from that pinned revision. The compressed model's SHA-256 is `3C5A84E8EF21C8245F07A9FE1F3EA2C0BF1366B2A2DB7ECC26668D491ECF8E79`; setup verifies it before extraction. TinyLID weights are downloaded locally and are not included in Git.

Speech fixtures downloaded by `Tests/Get-TinyAsrSamples.ps1` are from the public `google/fleurs` validation split (English, Russian, Ukrainian). Dataset metadata and original references are saved in the ignored fixture manifest, and the dataset source is attributed in the benchmark report. These recordings are test data, not application dependencies.

# Local speaker embeddings

Native/managed inference: [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx), NuGet `org.k2fsa.sherpa.onnx` pinned to `2.0.4` (Apache-2.0 package metadata; source revision `4d40f91e0ddedf4bc7937aee5a2ca5862785a745`). Runtime dependencies are restored by NuGet and are not committed.

Voice model: `3dspeaker_speech_campplus_sv_en_voxceleb_16k.onnx`, a [3D-Speaker / CAM++](https://github.com/modelscope/3D-Speaker) export distributed in the [sherpa-onnx speaker model release](https://github.com/k2-fsa/sherpa-onnx/releases/tag/speaker-recongition-models). The [publisher model card](https://modelscope.cn/models/iic/speech_campplus_sv_en_voxceleb_16k) declares Apache License 2.0. `Tools/Setup-SpeakerModel.ps1` downloads the model and verifies SHA-256 `98DAF9BCF1C8ABF3DB374FEC4C27A5EDA7C58705BB3F180D057B085A72A88BB5` (29,596,979 bytes). It also downloads and verifies the upstream Apache license at pinned 3D-Speaker revision `065629c313eaf1a01c65c640c46d77e61e9607b4`, retained at `Models/Speakers/3D-Speaker-LICENSE.txt` and copied with the model to build/publish output. Weights and downloaded license artifacts remain ignored by Git.
