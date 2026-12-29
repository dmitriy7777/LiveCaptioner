using System.Diagnostics;
using System.Text.Json;
using LiveCaptioner.Services.Diagnostics;
using LiveCaptioner.Services.Speech;
using NAudio.Wave;

var root = Path.GetFullPath(args[0]);
AppLogger.Initialize(root);
if (args.Contains("--boundary-audit")) return BoundaryChecks.Run(root, args[^1]);
var clusters = new SpeakerClustering(0.4);
Check(clusters.Observe([1, 0, 0], 0)?.SpeakerId == 1, "First voice was not enrolled.");
Check(clusters.Observe([1, 0, 0], 1) == null, "Same voice caused a switch.");
Check(clusters.Observe([0, 1, 0], 2)?.SpeakerId == 0, "Unconfirmed change was not marked unknown.");
Check(clusters.Observe([0, 1, 0], 3) == new SpeakerTurn(2, 2, 2), "Second voice was not confirmed.");
clusters.Observe([1, 0, 0], 4);
Check(clusters.Observe([1, 0, 0], 5) == new SpeakerTurn(4, 1, 4), "Returning voice got a new ID.");
Console.WriteLine("PASS: stable enrollment, provisional unknown, confirmed change and returning speaker.");
Check(new SpeakerClustering(0.4).Observe([1, 0, 0], 5) == new SpeakerTurn(5, 1),
    "First enrollment incorrectly labeled older, unobserved audio.");
var uncertain = new SpeakerClustering(0.4);
uncertain.Observe([1, 0, 0], 0);
uncertain.Observe([0, 1, 0], 2);
uncertain.Observe([0, 0, 1], 4);
Check(uncertain.Observe([1, 0, 0], 5) == new SpeakerTurn(2, 1),
    "Cancelled uncertainty left an earlier unknown interval behind.");

var timeline = new SpeakerTranscript();
TinyAsrWord[] words = [new("Hello", 0.1, 0.6), new("world.", 2.1, 2.6)];
timeline.Apply(new TinyAsrUpdate("partial", "Hello world.", Words: words));
timeline.Apply(new SpeakerTurn(0, 1));
timeline.Apply(new SpeakerTurn(2, 0));
Check(timeline.Render().Count == 2 && timeline.Render()[1].SpeakerId == 0, "Word/voice alignment failed.");
timeline.Apply(new TinyAsrUpdate("commit", "Hello world.", Words: words));
timeline.Apply(new SpeakerTurn(2, 2));
Check(string.Join(" ", timeline.Render().Select(r => r.Text)) == "Hello world." && timeline.Render()[1].SpeakerId == 2,
    "Late speaker confirmation lost/duplicated committed text.");
timeline.ClearText();
timeline.Apply(new TinyAsrUpdate("partial", "world. again", Words: [words[1], new("again", 3, 3.4)]));
Check(timeline.Render().Single() is { SpeakerId: 2, Text: "again" }, "Clear resurrected text or lost current identity.");
Console.WriteLine("PASS: partial/commit alignment, retrospective labels, no duplication and Clear preserves identity.");

var monologue = new SpeakerTranscript();
monologue.Apply(new SpeakerTurn(0, 1));
monologue.Apply(new TinyAsrUpdate("commit", "same voice continues", Words:
    [new("same", 0.2, 0.6), new("voice", 25, 25.4), new("continues", 65, 65.7)]));
Check(monologue.Render().Single() is { SpeakerId: 1, Text: "same voice continues", EndSeconds: 65.7 },
    "A continuing speaker was split by duration or silence.");
monologue.Apply(new SpeakerTurn(24, 0));
monologue.Apply(new SpeakerTurn(30, 2, 24));
Check(monologue.Render().Count == 2 && monologue.Render()[0].Text == "same voice" &&
    monologue.Render()[1].Text == "continues", "Later confirmation failed to restore the preceding speaker's words.");

var step = Enumerable.Range(0, 16000 * 8).Select(i => i < 16000 * 4.25 ? -1f : 1f).ToArray();
float[] Feature(float[] samples) => [samples.Count(x => x < 0), samples.Count(x => x > 0)];
double Match(float[] vector, int id) => SpeakerClustering.Cosine(vector, id == 1 ? [1, 0] : [0, 1]);
foreach (var coarse in new[] { 3.5, 5d })
{
    var refined = SpeakerBoundaryRefiner.Refine(coarse, 0, step, samples => samples, Feature, Match, 1, 2);
    Check(Math.Abs(refined - 4.25) <= 0.26, "Acoustic boundary search did not correct an early/late change.");
}
Check(SpeakerBoundaryRefiner.Refine(3.5, 0, step, samples => samples, _ => [1, 0], Match, 1, 2) == 3.5,
    "A boundary moved without evidence supporting both voices.");
Console.WriteLine("PASS: one row per continuing voice, corrected provisional ranges and early/late boundary refinement.");

var invalidRoot = Path.Combine(root, "Tests", "Artifacts", "speakers", "invalid-model");
Directory.CreateDirectory(Path.GetDirectoryName(SpeakerEmbeddingModel.ModelPath(invalidRoot))!);
File.WriteAllText(SpeakerEmbeddingModel.ModelPath(invalidRoot), "not an ONNX model");
try { using var invalid = new SpeakerEmbeddingModel(invalidRoot); throw new Exception("Corrupt model was accepted."); }
catch (InvalidDataException) { Console.WriteLine("PASS: corrupt model is rejected before invoking native inference."); }

float[] Read(string name, int? maximumSeconds = null)
{
    using var reader = new AudioFileReader(Path.Combine(root, "Tests", "Artifacts", "fleurs", name));
    Check(reader.WaveFormat.SampleRate == 16000 && reader.WaveFormat.Channels == 1, "Expected 16 kHz mono fixture.");
    var result = new List<float>(); var buffer = new float[16000]; int n;
    while ((n = reader.Read(buffer, 0, buffer.Length)) > 0) result.AddRange(buffer.AsSpan(0, n).ToArray());
    return maximumSeconds == null ? result.ToArray() : result.Take(maximumSeconds.Value * 16000).ToArray();
}
var pieces = new[] { Read("en-1548.wav"), Read("en-1620.wav", 7), Read("ru-1549.wav", 7), Read("uk-1526.wav", 7), Read("en-1548.wav") };
var mixed = new List<float>();
var bounds = new List<(double Start, double End)>();
foreach (var piece in pieces)
{
    mixed.AddRange(new float[19200]);
    var start = mixed.Count / 16000d;
    mixed.AddRange(piece);
    bounds.Add((start, mixed.Count / 16000d));
}
mixed.AddRange(new float[24000]);

var turns = new List<SpeakerTurn>();
var watch = Stopwatch.StartNew();
using (var detector = new OnlineSpeakerDiarizer(root, new(), turns.Add))
{
    for (var at = 0; at < mixed.Count; at += 1600) detector.Push(mixed.Skip(at).Take(1600).ToArray());
    detector.Finish();
}
int At(double seconds) => turns.LastOrDefault(t => t.StartSeconds <= seconds)?.SpeakerId ?? 0;
foreach (var (bound, index) in bounds.Select((b, i) => (b, i)))
    Console.WriteLine($"Fixture {index + 1} ({bound.Start:0.00}-{bound.End:0.00}s): middle speaker={At((bound.Start + bound.End) / 2)}, ending={At(bound.End - 0.4)}");
Console.WriteLine($"Voice-only pipeline: {mixed.Count / 16000d:0.00}s audio / {watch.Elapsed.TotalSeconds:0.00}s wall; turns=" +
    string.Join(", ", turns.Select(t => $"{t.StartSeconds:0.00}:{t.SpeakerId}")));
Check(At(bounds[0].End - 0.4) == 1 && At(bounds[^1].End - 0.4) == 1, "Repeated real voice was not recognized as Speaker 1.");
Check(At(bounds[1].End - 0.4) > 1, "A distinct real voice was not separated.");
var silentTurns = 0;
using (var silence = new OnlineSpeakerDiarizer(root, new(), _ => silentTurns++))
{ silence.Push(new float[16000 * 5]); silence.Finish(); }
Check(silentTurns == 0, "Silence created a speaker.");
Console.WriteLine("PASS: real voices, returning speaker, bounded windows and no speakers in silence.");
if (args.Contains("--voices-only")) return 0;

using (var fallback = new TinyAsrRecognitionService())
{
    var unavailable = false;
    fallback.SpeakerStatusReceived += (_, message) => unavailable |= message.Contains("unavailable");
    await fallback.StartAsync(root, "en", 2, 1, true, new(double.NaN));
    await fallback.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
    Check(unavailable, "Optional speaker failure was not reported.");
    Console.WriteLine("PASS: optional speaker failure leaves TinyASR startup/finalization functional.");
}

using var service = new TinyAsrRecognitionService();
var detectSpeakers = !args.Contains("--without-speakers");
var transcript = new SpeakerTranscript();
var languageEvents = new List<string>();
string? failure = null;
double? firstText = null;
var cpuBefore = Process.GetCurrentProcess().TotalProcessorTime;
service.TextReceived += (_, update) =>
{
    if (update.Kind == "language") languageEvents.Add(update.Text);
    if (update.Text.Length > 0 && update.Kind != "language") firstText ??= watch.Elapsed.TotalSeconds;
    transcript.Apply(update);
};
service.SpeakerTurnReceived += (_, turn) => transcript.Apply(turn);
service.ErrorReceived += (_, message) => failure = message;
await service.StartAsync(root, "auto", 2, 1, true, detectSpeakers ? new() : null);
watch.Restart();
for (var at = 0; at < mixed.Count; at += 160)
{
    var count = Math.Min(160, mixed.Count - at);
    var wait = (at + count) / 16000d - watch.Elapsed.TotalSeconds;
    if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait));
    var pcm = new byte[count * 2];
    for (var i = 0; i < count; i++)
    {
        var sample = (short)(Math.Clamp(mixed[at + i], -1, 1) * short.MaxValue);
        pcm[2 * i] = (byte)sample; pcm[2 * i + 1] = (byte)(sample >> 8);
    }
    service.AddPcm(pcm);
}
await service.StopAsync().WaitAsync(TimeSpan.FromSeconds(20));
var cpu = (Process.GetCurrentProcess().TotalProcessorTime - cpuBefore).TotalSeconds /
          watch.Elapsed.TotalSeconds / Environment.ProcessorCount * 100;
Check(failure == null, failure ?? "Recognition failed.");
var captions = transcript.Render();
foreach (var row in captions) Console.WriteLine($"{row.StartSeconds:0.00}-{row.EndSeconds:0.00} Speaker {row.SpeakerId}: {row.Text}");
if (detectSpeakers)
    Check(captions.Count > 2 && captions.Any(r => r.SpeakerId == 1) && captions.Any(r => r.SpeakerId > 1), "Speaker captions missing.");
Check(string.Join(" ", captions.Select(r => r.Text)).Split("satellite", StringSplitOptions.None).Length - 1 == 2,
    "Repeated English phrase was lost/duplicated.");
if (detectSpeakers)
    Check(captions.Last(r => r.Text.Contains("satellite", StringComparison.OrdinalIgnoreCase)).SpeakerId == 1,
        "Final English phrase has the wrong returning speaker.");
Check(languageEvents.Contains("ru") && languageEvents.Contains("uk") && languageEvents.Contains("en"), "Auto-language regression.");
Check(captions.All(r => r.StartSeconds >= 0 && r.EndSeconds <= mixed.Count / 16000d + 1), "Caption times reset or exceed the recording.");
Console.WriteLine($"PASS: paced 10ms Auto EN/RU/UK captions, speakers={detectSpeakers}; audio={mixed.Count / 16000d:0.00}s, wall={watch.Elapsed.TotalSeconds:0.00}s, firstText={firstText:0.00}s, CPU={cpu:0.0}%.");
var output = Path.Combine(root, "Tests", "Artifacts", "speakers");
Directory.CreateDirectory(output);
File.WriteAllText(Path.Combine(output, detectSpeakers ? "with-speakers.json" : "without-speakers.json"),
    JsonSerializer.Serialize(new { DetectSpeakers = detectSpeakers, AudioSeconds = mixed.Count / 16000d,
        WallSeconds = watch.Elapsed.TotalSeconds, FirstTextSeconds = firstText, CpuPercent = cpu, Captions = captions },
        new JsonSerializerOptions { WriteIndented = true }));
AppLogger.Shutdown();
return 0;

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
