using System.IO;
using System.Security.Cryptography;
using SherpaOnnx;

namespace LiveCaptioner.Services.Speech;

/// <summary>Local trained voice embeddings, independent of ASR language. Owned by one worker.</summary>
public sealed class SpeakerEmbeddingModel : IDisposable
{
    private readonly SpeakerEmbeddingExtractor _extractor;
    public static string ModelPath(string root) => Path.Combine(root, "Models", "Speakers",
        "3dspeaker_speech_campplus_sv_en_voxceleb_16k.onnx");
    public static bool IsReady(string root) => File.Exists(ModelPath(root));

    public SpeakerEmbeddingModel(string root)
    {
        if (!IsReady(root)) throw new FileNotFoundException("Run Tools/Setup-SpeakerModel.ps1 to install local speaker detection.");
        using (var input = File.OpenRead(ModelPath(root)))
        {
            if (Convert.ToHexString(SHA256.HashData(input)) != "98DAF9BCF1C8ABF3DB374FEC4C27A5EDA7C58705BB3F180D057B085A72A88BB5")
                throw new InvalidDataException("Speaker model checksum failed. Run Tools/Setup-SpeakerModel.ps1 to repair it.");
        }
        _extractor = new SpeakerEmbeddingExtractor(new SpeakerEmbeddingExtractorConfig
        {
            Model = ModelPath(root), NumThreads = 1, Provider = "cpu", Debug = 0
        });
    }

    public float[] Extract(float[] speech)
    {
        using var stream = _extractor.CreateStream();
        stream.AcceptWaveform(16000, speech);
        stream.InputFinished();
        if (!_extractor.IsReady(stream)) throw new InvalidOperationException("Not enough speech for a speaker embedding.");
        var vector = _extractor.Compute(stream);
        if (vector.Length == 0 || vector.Any(x => !float.IsFinite(x)))
            throw new InvalidDataException("Invalid speaker embedding.");
        return vector;
    }

    public void Dispose() => _extractor.Dispose();
}
