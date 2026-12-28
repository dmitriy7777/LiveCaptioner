using System.Diagnostics;
using System.Runtime.Intrinsics.X86;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using LiveCaptioner.Services.Speech;
using NAudio.Wave;

Console.OutputEncoding = Encoding.UTF8;
if (args.Length == 4 && args[0] is "--latency-audit" or "--latency-live")
    return await LatencyChecks.RunAsync(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]), args[3], args[0] == "--latency-live");
if (args.Length == 3 && args[0] == "--make-mixed")
    return AutoChecks.CreateMixedFile(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]));
if (args.Length == 3 && args[0] == "--auto-edges")
    return AutoChecks.CheckEdges(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]));
if (args.Length == 3 && args[0] == "--lid")
    return LanguageChecks.Run(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]));
if (args.Length == 3 && args[0] is "--auto-check" or "--auto-live")
    return await AutoChecks.RunAsync(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]), args[0] == "--auto-live");
if (args.Length == 3 && args[0] == "--smoke")
    return await ServiceChecks.RunAsync(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]));
if (args.Length < 3)
{
    Console.WriteLine("TinyAsrBench <project-root> <samples.json> <results.json> [threads=2] [beam=1] [realtime=false]");
    return 2;
}
var root = Path.GetFullPath(args[0]);
var manifest = Path.GetFullPath(args[1]);
var destination = Path.GetFullPath(args[2]);
var threads = args.Length > 3 ? int.Parse(args[3]) : 2;
var beam = args.Length > 4 ? int.Parse(args[4]) : 1;
var realtime = args.Length > 5 && bool.Parse(args[5]);
var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
var samples = JsonSerializer.Deserialize<Sample[]>(File.ReadAllText(manifest), options)!;
var results = new List<object>();
using var process = Process.GetCurrentProcess();
foreach (var sample in samples)
{
    var inputPath = Path.Combine(Path.GetDirectoryName(manifest)!, sample.File);
    using var reader = new AudioFileReader(inputPath);
    if (reader.WaveFormat.Channels != 1 || reader.WaveFormat.SampleRate != 16000)
        throw new InvalidOperationException("Benchmark fixtures must be 16 kHz mono.");
    var pcm = new List<float>();
    var buffer = new float[16000];
    int read;
    while ((read = reader.Read(buffer, 0, buffer.Length)) > 0) pcm.AddRange(buffer.AsSpan(0, read).ToArray());
    var duration = pcm.Count / 16000d;
    pcm.AddRange(new float[32000]); // Two seconds of silence to exercise VAD/end-of-turn handling.
    var loadWatch = Stopwatch.StartNew();
    using var session = new TinyAsrSession(root, sample.Language, threads, beam, lowCpu: true);
    var loadMs = loadWatch.Elapsed.TotalMilliseconds;
    var committed = new StringBuilder();
    var partial = "";
    double? firstAudio = null, firstWall = null;
    var compute = new Stopwatch();
    var maxLag = 0d;
    var cpuStart = process.TotalProcessorTime;
    var wall = Stopwatch.StartNew();
    void Consume(IReadOnlyList<TinyAsrUpdate> updates, double audioPosition)
    {
        foreach (var update in updates)
        {
            if (!string.IsNullOrWhiteSpace(update.Text) && firstAudio == null)
            {
                firstAudio = audioPosition;
                firstWall = wall.Elapsed.TotalSeconds;
            }
            if (update.Kind == "commit")
            {
                if (committed.Length > 0 && update.Text.Length > 0) committed.Append(' ');
                committed.Append(update.Text);
                partial = "";
            }
            else partial = update.Text;
        }
    }
    for (var position = 0; position < pcm.Count; position += 1600)
    {
        var chunk = pcm.Skip(position).Take(Math.Min(1600, pcm.Count - position)).ToArray();
        var audioPosition = (position + chunk.Length) / 16000d;
        if (realtime)
        {
            var delay = audioPosition - wall.Elapsed.TotalSeconds;
            if (delay > 0) Thread.Sleep(TimeSpan.FromSeconds(delay));
        }
        compute.Start();
        var updates = session.Push(chunk);
        compute.Stop();
        Consume(updates, audioPosition);
        if (realtime) maxLag = Math.Max(maxLag, wall.Elapsed.TotalSeconds - audioPosition);
    }
    var finishWatch = Stopwatch.StartNew();
    compute.Start();
    Consume(session.Finish(), pcm.Count / 16000d);
    compute.Stop();
    var finishMs = finishWatch.Elapsed.TotalMilliseconds;
    var wallSeconds = wall.Elapsed.TotalSeconds;
    var cpuSeconds = (process.TotalProcessorTime - cpuStart).TotalSeconds;
    var text = committed.ToString().Trim();
    if (text.Length == 0) throw new InvalidOperationException($"No final text: {sample.Language}/{sample.Id}; partial={partial}");
    var referenceWords = Words(sample.Reference);
    var outputWords = Words(text);
    var errors = Distance(referenceWords, outputWords);
    var result = new
    {
        sample.Language, sample.Id, sample.File, sample.Reference, Transcript = text,
        AudioSeconds = duration, Threads = threads, Beam = beam, LowCpu = true, Realtime = realtime,
        LoadMs = loadMs, ComputeSeconds = compute.Elapsed.TotalSeconds, Rtf = compute.Elapsed.TotalSeconds / duration,
        WallSeconds = wallSeconds, FirstTextAudioSeconds = firstAudio, FirstTextWallSeconds = firstWall,
        MaxLagMs = maxLag * 1000, FinishMs = finishMs, CpuSeconds = cpuSeconds,
        AverageCpuPercent = cpuSeconds / wallSeconds / Environment.ProcessorCount * 100,
        PeakWorkingSetMb = process.PeakWorkingSet64 / 1048576d,
        WordErrors = errors, ReferenceWords = referenceWords.Length, Wer = errors / (double)referenceWords.Length
    };
    results.Add(result);
    Console.WriteLine($"{sample.Language}/{sample.Id}: audio={duration:F2}s, compute={compute.Elapsed.TotalSeconds:F2}s, RTF={result.Rtf:F3}, first={firstWall:F2}s, WER={result.Wer:P0}, CPU={result.AverageCpuPercent:F1}%, lag={result.MaxLagMs:F0}ms\n  {text}");
}
Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
File.WriteAllText(destination, JsonSerializer.Serialize(new
{
    Timestamp = DateTimeOffset.Now, Machine = Environment.MachineName, LogicalProcessors = Environment.ProcessorCount,
    Avx2 = Avx2.IsSupported, Fma = Fma.IsSupported, Notes = "Short FLEURS validation clips; punctuation/case ignored for WER. Compute includes 2 seconds tail silence and finalization; no accuracy generalization.", Results = results
}, options));
return 0;

static string[] Words(string text) => Regex.Matches(text.ToLowerInvariant().Replace('’', '\''), @"[\p{L}\p{N}]+(?:'[\p{L}\p{N}]+)*").Select(x => x.Value).ToArray();
static int Distance(string[] left, string[] right)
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
internal sealed record Sample(string Language, string File, string Reference, string Source, string Config, string Split, int Id);
