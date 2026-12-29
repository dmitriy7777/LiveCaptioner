using System.Diagnostics;
using System.Text.Json;
using LiveCaptioner.Services.Speech;
using NAudio.Wave;

internal static class BoundaryChecks
{
    internal static int Run(string root, string label)
    {
        float[] Read(string name, double from, double duration)
        {
            using var reader = new AudioFileReader(Path.Combine(root, "Tests", "Artifacts", "fleurs", name));
            var data = new List<float>(); var block = new float[16000]; int n;
            while ((n = reader.Read(block, 0, block.Length)) > 0) data.AddRange(block.AsSpan(0, n).ToArray());
            return data.Skip((int)(from * 16000)).Take((int)(duration * 16000)).ToArray();
        }
        var a = Read("en-1548.wav", 0.6, 5.4);
        var b = Read("en-1620.wav", 0.2, 7);
        var runs = new List<object>();
        var wrongWords = 0;
        foreach (var gap in new[] { 0d, 0.35, 1.2 })
        {
            var audio = a.Concat(new float[(int)(gap * 16000)]).Concat(b)
                .Concat(new float[(int)(gap * 16000)]).Concat(a).Concat(new float[24000]).ToArray();
            var cuts = new[] { a.Length / 16000d + gap, (a.Length + b.Length) / 16000d + gap * 2 };
            var transcript = new SpeakerTranscript();
            var changes = new List<SpeakerTurn>();
            var words = new List<TinyAsrWord>();
            var cacheFolder = Path.Combine(root, "Tests", "Artifacts", "speakers");
            Directory.CreateDirectory(cacheFolder);
            var cache = Path.Combine(cacheFolder, $"boundary-words-gap-{(int)(gap * 1000)}.json");
            if (File.Exists(cache)) words.AddRange(JsonSerializer.Deserialize<TinyAsrWord[]>(File.ReadAllText(cache))!);
            else
            {
                // Decode once, separately from the voice matcher: compare exactly the same timed words.
                using var asr = new TinyAsrAutoSession(root, 2, 1, true, onUpdate: update =>
                {
                    if (update.Kind == "commit" && update.Words != null) words.AddRange(update.Words);
                });
                for (var at = 0; at < audio.Length; at += 1600)
                    asr.Push(audio.AsSpan(at, Math.Min(1600, audio.Length - at)).ToArray());
                asr.Finish();
                File.WriteAllText(cache, JsonSerializer.Serialize(words));
            }
            transcript.Apply(new TinyAsrUpdate("commit", "", Words: words));
            var watch = Stopwatch.StartNew();
            using var detector = new OnlineSpeakerDiarizer(root, new(), turn => { changes.Add(turn); transcript.Apply(turn); });
            for (var at = 0; at < audio.Length; at += 1600)
            {
                var block = audio.AsSpan(at, Math.Min(1600, audio.Length - at)).ToArray();
                detector.Push(block);
            }
            detector.Finish();
            var rows = transcript.Render();
            var errors = 0;
            foreach (var word in words)
            {
                var midpoint = (word.StartSeconds + word.EndSeconds) / 2;
                var expected = midpoint < cuts[0] || midpoint >= cuts[1] ? 1 : 2;
                var actual = rows.LastOrDefault(r => r.StartSeconds <= midpoint && r.EndSeconds >= midpoint)?.SpeakerId ?? 0;
                if (actual != expected) errors++;
            }
            Console.WriteLine($"BOUNDARY {label}: gap={gap:0.00}s, words={words.Count}, mismatched={errors}, wall={watch.Elapsed.TotalSeconds:0.00}s; turns=" +
                string.Join(", ", changes.Where(t => t.SpeakerId > 0).Select(t => $"{t.StartSeconds:0.00}:{t.SpeakerId}")));
            wrongWords += errors;
            foreach (var row in rows) Console.WriteLine($"  {row.StartSeconds:0.00}-{row.EndSeconds:0.00} Speaker {row.SpeakerId}: {row.Text}");
            runs.Add(new { GapSeconds = gap, WordCount = words.Count, WrongSpeakerWords = errors, WallSeconds = watch.Elapsed.TotalSeconds,
                Changes = changes, Captions = rows, Words = words });
        }
        var folder = Path.Combine(root, "Tests", "Artifacts", "speakers");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, $"boundary-{label}.json"), JsonSerializer.Serialize(runs, new JsonSerializerOptions { WriteIndented = true }));
        if (label == "after" && wrongWords != 0) throw new Exception($"Boundary regression: {wrongWords} words assigned to the wrong speaker.");
        return 0;
    }
}
