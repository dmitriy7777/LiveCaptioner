using System.Text;
using System.Text.Json;
using LiveCaptioner.Services.Audio;
using LiveCaptioner.Services.Speech;
using NAudio.Wave;

internal static class ServiceChecks
{
    internal static async Task<int> RunAsync(string root, string manifest)
    {
        var samples = JsonSerializer.Deserialize<Sample[]>(File.ReadAllText(manifest),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        using (var invalid = new TinyAsrRecognitionService())
        {
            try { await invalid.StartAsync(root, "de", 2, 1, true); throw new Exception("Unsupported language was accepted unexpectedly."); }
            catch (ArgumentException) { Console.WriteLine("PASS: unsupported language fails cleanly."); }
        }
        foreach (var sample in samples.GroupBy(x => x.Language).Select(x => x.First()))
        {
            using var service = new TinyAsrRecognitionService();
            var transcript = new StringBuilder();
            var updates = 0;
            string? failure = null;
            service.TextReceived += (_, update) =>
            {
                if (!string.IsNullOrEmpty(update.Text)) Interlocked.Increment(ref updates);
                if (update.Kind == "commit") transcript.Append(update.Text).Append(' ');
            };
            service.ErrorReceived += (_, message) => failure = message;
            await service.StartAsync(root, sample.Language, 2, 1, true);
            using var wav = new WaveFileReader(Path.Combine(Path.GetDirectoryName(manifest)!, sample.File));
            var converter = new PcmMonoConverter(wav.WaveFormat, 16000);
            var bytes = new byte[wav.WaveFormat.AverageBytesPerSecond / 10];
            int read;
            while ((read = wav.Read(bytes, 0, bytes.Length)) > 0)
            {
                service.AddPcm(converter.Convert(bytes, read));
                await Task.Delay(100);
            }
            // Deliberately no artificial silence: Stop must drain audio and commit the last sentence.
            await service.StopAsync().WaitAsync(TimeSpan.FromSeconds(20));
            if (failure != null) throw new Exception(failure);
            if (updates == 0 || string.IsNullOrWhiteSpace(transcript.ToString()))
                throw new Exception($"No final transcript after Stop for {sample.Language}.");
            if (sample.Language != "en" && !transcript.ToString().Any(c => c >= '\u0400' && c <= '\u04ff'))
                throw new Exception("Cyrillic text was lost.");
            Console.WriteLine($"PASS: {sample.Language}, {updates} updates, stop flush: {transcript}");
        }
        using (var missing = new TinyAsrRecognitionService())
        {
            try
            {
                await missing.StartAsync(Path.Combine(root, "Tests", "Artifacts", "missing-model"), "en", 2, 1, true);
                throw new Exception("Missing model was accepted unexpectedly.");
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("TinyASR model:"))
            { Console.WriteLine("PASS: missing model fails cleanly."); }
        }
        // Lifecycle after a failed load: subsequent startup must still work.
        using (var restart = new TinyAsrRecognitionService())
        {
            await restart.StartAsync(root, "en", 2, 1, true);
            await restart.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
            await restart.StopAsync();
        }
        Console.WriteLine("PASS: empty session, repeated stop and restart after failed model load.");
        return 0;
    }
}
