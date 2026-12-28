using System.Diagnostics;
using System.Text.Json;
using LiveCaptioner.Services.Speech;
using NAudio.Wave;

internal static class LanguageChecks
{
    internal static int Run(string root, string manifest)
    {
        var samples = JsonSerializer.Deserialize<Sample[]>(File.ReadAllText(manifest),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        using var detector = new TinyLidDetector(root);
        if (detector.Detect(new float[48000]) != null) throw new Exception("Silence was assigned a language.");
        var results = new List<object>();
        foreach (var sample in samples)
        {
            var pcm = Read(Path.Combine(Path.GetDirectoryName(manifest)!, sample.File));
            foreach (var seconds in new[] { 0.8, 1.2, 1.6, 2.0, 2.4, 4.0, 30.0 })
            {
                var clip = pcm.Take((int)(seconds * 16000)).ToArray();
                var watch = Stopwatch.StartNew();
                var detected = detector.Detect(clip);
                var ms = watch.Elapsed.TotalMilliseconds;
                results.Add(new { sample.Language, sample.Id, PrefixSeconds = Math.Min(seconds, pcm.Length / 16000d),
                    Detected = detected?.Language, detected?.Confidence, Milliseconds = ms });
                Console.WriteLine($"{sample.Language}/{sample.Id} {Math.Min(seconds, pcm.Length / 16000d):F1}s: {detected?.Language} {detected?.Confidence:P1}, {ms:F0}ms");
            }
        }
        var path = Path.Combine(root, "Tests", "Artifacts", "tinylid-results.json");
        File.WriteAllText(path, JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    internal static float[] Read(string path)
    {
        using var reader = new AudioFileReader(path);
        if (reader.WaveFormat.Channels != 1 || reader.WaveFormat.SampleRate != 16000)
            throw new InvalidDataException("Tests require 16 kHz mono WAV.");
        var samples = new List<float>();
        var buffer = new float[16000];
        int count;
        while ((count = reader.Read(buffer, 0, buffer.Length)) > 0) samples.AddRange(buffer.AsSpan(0, count).ToArray());
        return samples.ToArray();
    }
}
