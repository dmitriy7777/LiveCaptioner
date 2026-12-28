using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using LiveCaptioner.Services.Speech;

internal static class LatencyChecks
{
    internal static async Task<int> RunAsync(string root, string manifest, string label, bool live)
    {
        if (!Regex.IsMatch(label, "^[a-zA-Z0-9-]+$")) throw new ArgumentException("Use a simple result label.");
        var samples = JsonSerializer.Deserialize<Sample[]>(File.ReadAllText(manifest),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var folder = Path.GetDirectoryName(manifest)!;
        if (!live)
        {
            var reports = new List<object>();
            var totalWords = 0;
            var totalErrors = 0;
            var wrongInitial = 0;
            var wrongEvents = 0;
            foreach (var sample in samples)
            {
                var pcm = LanguageChecks.Read(Path.Combine(folder, sample.File));
                using var session = new TinyAsrAutoSession(root);
                var updates = new List<TinyAsrUpdate>();
                double? firstInputSeconds = null;
                var watch = Stopwatch.StartNew();
                for (var at = 0; at < pcm.Length; at += 1600)
                {
                    var count = Math.Min(1600, pcm.Length - at);
                    var batch = session.Push(pcm.AsSpan(at, count).ToArray());
                    if (firstInputSeconds == null && batch.Any(x => x.Kind is "partial" or "commit" && x.Text.Length > 0))
                        firstInputSeconds = (at + count) / 16000d;
                    updates.AddRange(batch);
                }
                updates.AddRange(session.Finish());
                var text = string.Join(" ", updates.Where(x => x.Kind == "commit").Select(x => x.Text));
                var languages = updates.Where(x => x.Kind == "language").Select(x => x.Text).ToArray();
                var words = Words(sample.Reference);
                var errors = Distance(words, Words(text));
                totalWords += words.Length;
                totalErrors += errors;
                if (languages.FirstOrDefault() != sample.Language) wrongInitial++;
                wrongEvents += languages.Count(x => x != sample.Language);
                reports.Add(new { sample.Language, sample.Id, Transcript = text, Languages = languages,
                    WordErrors = errors, ReferenceWords = words.Length, FirstInputSeconds = firstInputSeconds,
                    AudioSeconds = pcm.Length / 16000d, ComputeSeconds = watch.Elapsed.TotalSeconds });
                Console.WriteLine($"{label} {sample.Language}/{sample.Id}: {string.Join(",", languages)}, words={errors}/{words.Length}, first input={firstInputSeconds:F1}s");
            }
            var result = new { Label = label, Clips = samples.Length, WordErrors = totalErrors, ReferenceWords = totalWords,
                Wer = totalErrors / (double)totalWords, InitialLanguageErrors = wrongInitial, WrongLanguageEvents = wrongEvents, Results = reports };
            Save(root, $"latency-quality-{label}.json", result);
            Console.WriteLine($"{label}: WER={result.Wer:P2} ({totalErrors}/{totalWords}), initial language errors={wrongInitial}, wrong events={wrongEvents}");
        }
        else
        {
            var pcm = new List<float>();
            var starts = new Dictionary<string, double>();
            foreach (var code in new[] { "en", "ru", "uk" })
            {
                starts[code] = pcm.Count / 16000d;
                pcm.AddRange(LanguageChecks.Read(Path.Combine(folder, samples.First(x => x.Language == code).File)));
                pcm.AddRange(new float[32000]);
            }
            using var service = new TinyAsrRecognitionService();
            using var process = Process.GetCurrentProcess();
            var clock = new Stopwatch();
            var first = new Dictionary<string, double>();
            var detected = "";
            string? failure = null;
            var committed = new List<string>();
            var languages = new List<string>();
            service.TextReceived += (_, update) =>
            {
                if (update.Kind == "language") { detected = update.Text; languages.Add(detected); }
                if (update.Kind is "partial" or "commit" && update.Text.Length > 0 && starts.ContainsKey(detected) && !first.ContainsKey(detected))
                {
                    first[detected] = clock.Elapsed.TotalSeconds - starts[detected];
                    Console.WriteLine($"{label} {detected}: first text {first[detected]:F3}s after clip start");
                }
                if (update.Kind == "commit") committed.Add(update.Text);
            };
            service.ErrorReceived += (_, message) => failure = message;
            await service.StartAsync(root, "auto", 2, 1, true);
            var cpuStart = process.TotalProcessorTime;
            clock.Start();
            for (var at = 0; at < pcm.Count; at += 1600)
            {
                var count = Math.Min(1600, pcm.Count - at);
                var delay = (at + count) / 16000d - clock.Elapsed.TotalSeconds;
                if (delay > 0) await Task.Delay(TimeSpan.FromSeconds(delay));
                var bytes = new byte[count * 2];
                for (var i = 0; i < count; i++)
                {
                    var sample = (short)(Math.Clamp(pcm[at + i], -1, 1) * short.MaxValue);
                    bytes[2 * i] = (byte)sample; bytes[2 * i + 1] = (byte)(sample >> 8);
                }
                service.AddPcm(bytes);
            }
            await service.StopAsync().WaitAsync(TimeSpan.FromSeconds(20));
            if (failure != null || first.Count != 3) throw new Exception(failure ?? "Missing live language/caption.");
            var cpu = (process.TotalProcessorTime - cpuStart).TotalSeconds / clock.Elapsed.TotalSeconds / Environment.ProcessorCount * 100;
            Save(root, $"latency-live-{label}.json", new { Label = label, FirstTextSeconds = first, Languages = languages,
                AudioSeconds = pcm.Count / 16000d, WallSeconds = clock.Elapsed.TotalSeconds, CpuPercent = cpu,
                Transcript = string.Join(" ", committed) });
            Console.WriteLine($"{label}: average first text={first.Values.Average():F3}s, CPU={cpu:F2}%");
        }
        return 0;
    }

    private static void Save(string root, string file, object value) => File.WriteAllText(
        Path.Combine(root, "Tests", "Artifacts", file), JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
    private static string[] Words(string text) => Regex.Matches(text.ToLowerInvariant().Replace('’', '\''),
        @"[\p{L}\p{N}]+(?:'[\p{L}\p{N}]+)*").Select(x => x.Value).ToArray();
    private static int Distance(string[] left, string[] right)
    {
        var previous = Enumerable.Range(0, right.Length + 1).ToArray();
        for (var i = 1; i <= left.Length; i++)
        {
            var row = new int[right.Length + 1]; row[0] = i;
            for (var j = 1; j <= right.Length; j++)
                row[j] = Math.Min(Math.Min(row[j - 1] + 1, previous[j] + 1), previous[j - 1] + (left[i - 1] == right[j - 1] ? 0 : 1));
            previous = row;
        }
        return previous[right.Length];
    }
}
