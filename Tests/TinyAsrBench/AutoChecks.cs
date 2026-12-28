using System.Diagnostics;
using System.Text.Json;
using LiveCaptioner.Services.Speech;
using NAudio.Wave;

internal static class AutoChecks
{
    internal static int CheckEdges(string root, string manifest)
    {
        var samples = JsonSerializer.Deserialize<Sample[]>(File.ReadAllText(manifest),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var folder = Path.GetDirectoryName(manifest)!;
        var delivered = new List<TinyAsrUpdate>();
        using (var shortSession = new TinyAsrAutoSession(root, onUpdate: delivered.Add))
        {
            var pcm = LanguageChecks.Read(Path.Combine(folder, samples.First(x => x.Language == "en").File)).Take(35200).ToArray();
            var events = shortSession.Push(pcm).ToList(); // One larger packet; stop before the normal detection deadline.
            events.AddRange(shortSession.Finish());
            if (!events.SequenceEqual(delivered)) throw new Exception("Streaming delivery lost, duplicated or reordered events.");
            if (!events.Any(x => x.Kind == "commit" && x.Text.Length > 0)) throw new Exception("Short final phrase was lost.");
            if (shortSession.Finish().Count != 0) throw new Exception("Repeated Finish duplicated output.");
            Console.WriteLine("PASS: short buffered phrase flushed at Stop, large input packet and repeated Finish.");
        }
        using (var longSession = new TinyAsrAutoSession(root))
        {
            var pcm = LanguageChecks.Read(Path.Combine(folder, samples.First(x => x.Language == "en" && x.Id == 1620).File));
            var events = new List<TinyAsrUpdate>();
            for (var repeat = 0; repeat < 3; repeat++)
                for (var at = 0; at < pcm.Length; at += 1600)
                    events.AddRange(longSession.Push(pcm.AsSpan(at, Math.Min(1600, pcm.Length - at)).ToArray()));
            events.AddRange(longSession.Finish());
            var languages = events.Where(x => x.Kind == "language").ToArray();
            var text = string.Join(" ", events.Where(x => x.Kind == "commit").Select(x => x.Text));
            if (languages.Length < 2 || languages.Any(x => x.Text != "en") || text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 70)
                throw new Exception("Long speech did not continue across automatic boundaries.");
            Console.WriteLine($"PASS: {pcm.Length * 3 / 16000d:F2}s continuous input, {languages.Length} English utterances, recognition continues.");
        }
        return 0;
    }

    internal static int CreateMixedFile(string root, string manifest)
    {
        var samples = JsonSerializer.Deserialize<Sample[]>(File.ReadAllText(manifest),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var pcm = Mixed(samples, manifest, ["en", "ru", "uk"]);
        var path = Path.Combine(root, "Tests", "Artifacts", "auto-en-ru-uk.wav");
        using var writer = new WaveFileWriter(path, new WaveFormat(16000, 16, 1));
        writer.WriteSamples(pcm, 0, pcm.Length);
        Console.WriteLine(path);
        return 0;
    }

    internal static async Task<int> RunAsync(string root, string manifest, bool live)
    {
        var samples = JsonSerializer.Deserialize<Sample[]>(File.ReadAllText(manifest),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var reports = new List<object>();
        if (!live)
        {
            using (var silent = new TinyAsrAutoSession(root))
            {
                var events = new List<TinyAsrUpdate>();
                for (var i = 0; i < 100; i++) events.AddRange(silent.Push(new float[1600]));
                events.AddRange(silent.Finish());
                if (events.Any(x => !string.IsNullOrWhiteSpace(x.Text))) throw new Exception("Silence produced text/language.");
                Console.WriteLine("PASS: ten seconds of silence produce no language or transcript.");
            }
            foreach (var sample in samples)
            {
                var pcm = LanguageChecks.Read(Path.Combine(Path.GetDirectoryName(manifest)!, sample.File));
                using var session = new TinyAsrAutoSession(root);
                var events = new List<TinyAsrUpdate>();
                var watch = Stopwatch.StartNew();
                for (var at = 0; at < pcm.Length; at += 1600)
                    events.AddRange(session.Push(pcm.AsSpan(at, Math.Min(1600, pcm.Length - at)).ToArray()));
                events.AddRange(session.Finish());
                var languages = events.Where(x => x.Kind == "language").Select(x => x.Text).ToArray();
                var text = string.Join(" ", events.Where(x => x.Kind == "commit").Select(x => x.Text));
                reports.Add(new { sample.Language, sample.Id, Languages = languages, Transcript = text,
                    AudioSeconds = pcm.Length / 16000d, ComputeSeconds = watch.Elapsed.TotalSeconds });
                Console.WriteLine($"{sample.Language}/{sample.Id}: {string.Join(",", languages)}, {watch.Elapsed.TotalSeconds:F2}s\n  {text}");
                if (languages.Length == 0 || languages[0] != sample.Language || string.IsNullOrWhiteSpace(text))
                    throw new Exception($"Wrong/empty initial auto result for {sample.Language}/{sample.Id}.");
            }
            // Both orders exercise language changes in ONE session, not separate Starts or hardcoded positions.
            foreach (var order in new[] { new[] { "en", "ru", "uk" }, new[] { "uk", "ru", "en" } })
            {
                var pcm = Mixed(samples, manifest, order);
                using var session = new TinyAsrAutoSession(root);
                var events = new List<TinyAsrUpdate>();
                for (var at = 0; at < pcm.Length; at += 1600)
                    events.AddRange(session.Push(pcm.AsSpan(at, Math.Min(1600, pcm.Length - at)).ToArray()));
                events.AddRange(session.Finish());
                ValidateMixed(events, order);
            }
            File.WriteAllText(Path.Combine(root, "Tests", "Artifacts", "auto-results.json"),
                JsonSerializer.Serialize(reports, new JsonSerializerOptions { WriteIndented = true }));
        }
        else
        {
            var order = new[] { "en", "ru", "uk" };
            var pcm = Mixed(samples, manifest, order);
            using var service = new TinyAsrRecognitionService();
            var events = new List<TinyAsrUpdate>();
            string? failure = null;
            double? firstText = null;
            using var process = Process.GetCurrentProcess();
            var watch = new Stopwatch();
            service.TextReceived += (_, update) =>
            {
                events.Add(update);
                if (update.Kind == "language") Console.WriteLine($"{watch.Elapsed.TotalSeconds:F2}s: {update.Text} ({update.Confidence:P0})");
                if (update.Kind is "partial" or "commit" && update.Text.Length > 0) firstText ??= watch.Elapsed.TotalSeconds;
            };
            service.ErrorReceived += (_, message) => failure = message;
            await service.StartAsync(root, "auto", 2, 1, true);
            var cpuStart = process.TotalProcessorTime;
            watch.Start();
            for (var at = 0; at < pcm.Length; at += 1600)
            {
                var count = Math.Min(1600, pcm.Length - at);
                var wait = (at + count) / 16000d - watch.Elapsed.TotalSeconds;
                if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait));
                var bytes = new byte[count * 2];
                for (var i = 0; i < count; i++)
                {
                    var sample = (short)(Math.Clamp(pcm[at + i], -1, 1) * short.MaxValue);
                    bytes[2 * i] = (byte)sample; bytes[2 * i + 1] = (byte)(sample >> 8);
                }
                service.AddPcm(bytes);
            }
            await service.StopAsync().WaitAsync(TimeSpan.FromSeconds(20));
            if (failure != null) throw new Exception(failure);
            ValidateMixed(events, order);
            var cpu = (process.TotalProcessorTime - cpuStart).TotalSeconds / watch.Elapsed.TotalSeconds / Environment.ProcessorCount * 100;
            Console.WriteLine($"PASS: real-time auto, audio={pcm.Length / 16000d:F2}s, elapsed={watch.Elapsed.TotalSeconds:F2}s, first text={firstText:F2}s, CPU={cpu:F1}%");
            File.WriteAllText(Path.Combine(root, "Tests", "Artifacts", "auto-live-results.json"), JsonSerializer.Serialize(new
            {
                AudioSeconds = pcm.Length / 16000d, WallSeconds = watch.Elapsed.TotalSeconds,
                FirstTextSeconds = firstText, AverageCpuPercent = cpu, PeakWorkingSetMb = process.PeakWorkingSet64 / 1048576d,
                Languages = events.Where(x => x.Kind == "language").Select(x => new { x.Text, x.Confidence })
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        return 0;
    }

    private static float[] Mixed(Sample[] samples, string manifest, string[] order)
    {
        var pcm = new List<float>();
        foreach (var language in order)
        {
            var sample = samples.First(x => x.Language == language);
            pcm.AddRange(LanguageChecks.Read(Path.Combine(Path.GetDirectoryName(manifest)!, sample.File)));
            pcm.AddRange(new float[32000]);
        }
        return pcm.ToArray();
    }

    private static void ValidateMixed(List<TinyAsrUpdate> events, string[] order)
    {
        var languages = events.Where(x => x.Kind == "language").Select(x => x.Text).ToArray();
        var transitions = new List<string>();
        foreach (var language in languages)
            if (transitions.Count == 0 || transitions[^1] != language) transitions.Add(language);
        var text = string.Join(" ", events.Where(x => x.Kind == "commit").Select(x => x.Text));
        Console.WriteLine($"Mixed: {string.Join(" -> ", transitions)}\n  {text}");
        if (!transitions.SequenceEqual(order)) throw new Exception("Automatic language transitions did not match the audio.");
        foreach (var word in new[] { "When", "satellite", "Они", "добычу", "Потім", "ініціатив" })
            if (!text.Contains(word, StringComparison.OrdinalIgnoreCase)) throw new Exception("Lost phrase start/end: " + word);
    }
}
