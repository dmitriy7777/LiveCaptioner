using System.Diagnostics;
using LiveCaptioner.Services.Audio;
using LiveCaptioner.Services.Diagnostics;
using LiveCaptioner.Services.Speech;
using NAudio.Wave;

if (args.Length != 1) throw new ArgumentException("Pass the LiveCaptioner project directory.");
var root = Path.GetFullPath(args[0]);
var artifacts = Path.Combine(root, "Tests", "Artifacts", "diagnostics", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(artifacts);

// Simulate a busy worker: packets keep arriving but no reader drains them yet.
foreach (var packetMs in new[] { 1, 10, 100 })
{
    var queue = new PcmAudioQueue(16000, 6);
    var count = 6000 / packetMs;
    for (var i = 0; i < count; i++)
        Check(queue.TryWrite(new byte[packetMs * 32]), $"Premature overflow at {packetMs}ms packet {i}.");
    Check(queue.QueuedSamples == 96000, "Queue duration differs from six seconds.");
    Check(queue.QueuedPackets == count, "Queue packet count is unavailable or incorrect.");
    Check(!queue.TryWrite(new byte[packetMs * 32]), "Queue exceeded the real duration limit.");
    var samples = 0;
    while (queue.TryRead(out var pcm)) samples += pcm.Length / 2;
    Check(samples == 96000 && queue.QueuedSamples == 0, "Queued samples lost or accounting failed.");
    queue.Complete();
    Check(!queue.TryWrite(new byte[320]), "Completed queue accepted more input.");
    Check(queue.QueuedSamples == 0, "Rejected input changed queue accounting.");
    Check(queue.QueuedPackets == 0, "Rejected/drained input changed packet accounting.");
    Console.WriteLine($"PASS: {packetMs}ms packets retain exactly six seconds; no hidden packet-count limit.");
}

var logFolder = Path.Combine(artifacts, "Logs");
Directory.CreateDirectory(logFolder);
var old = Path.Combine(logFolder, "livecaptioner-expired.log");
File.WriteAllText(old, "old");
File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-9));
var unrelated = Path.Combine(logFolder, "keep.txt");
File.WriteAllText(unrelated, "not a diagnostic log");
var log = new RetainedLogWriter(logFolder, new LogRetentionOptions(7, 3, 2048, 512));
Check(!File.Exists(old) && File.Exists(unrelated), "Age cleanup removed the wrong files.");
for (var i = 0; i < 50; i++) log.Append($"{i:D3}: " + new string('x', 120));
log.Prune();
var files = Directory.GetFiles(logFolder, "livecaptioner-*.log");
Check(files.Length <= 3, "Log count is unbounded.");
Check(files.Sum(p => new FileInfo(p).Length) <= 2048, "Total log size is unbounded.");
Check(files.All(p => new FileInfo(p).Length <= 512), "Log segment is too large.");
var recent = log.CurrentFilePath;
Check(File.ReadAllText(recent).Contains("049:"), "Last log entry was not persisted.");
Check(File.Exists(recent) && File.Exists(unrelated), "Recent session log was not retained.");
var second = new RetainedLogWriter(logFolder, new LogRetentionOptions(7, 3, 2048, 512));
Check(File.Exists(recent), "A subsequent launch deleted the recent prior session.");
Console.WriteLine("PASS: persistent logs, rotation, age/count/size limits, own-files-only cleanup, prior-session retention.");

var sizeFolder = Path.Combine(artifacts, "SizeBudget");
var sizeLog = new RetainedLogWriter(sizeFolder, new LogRetentionOptions(7, 100, 1536, 512));
for (var i = 0; i < 80; i++)
{
    sizeLog.Append(new string('x', 170));
    Check(Directory.GetFiles(sizeFolder, "livecaptioner-*.log").Sum(p => new FileInfo(p).Length) <= 1536,
        "Size cap was exceeded between cleanup passes.");
}
Console.WriteLine("PASS: total size remains bounded between rotations, independently of the file-count limit.");

// Reproduce a transient 1.8-second stall while Windows-style 10ms PCM packets continue arriving.
// The former 128-packet queue would overflow after only ~1.28 seconds in this situation.
var fixture = Path.Combine(root, "Tests", "Artifacts", "fleurs", "en-1548.wav");
using var reader = new AudioFileReader(fixture);
var audio = new List<float>();
var buffer = new float[16000];
int read;
while ((read = reader.Read(buffer, 0, buffer.Length)) > 0) audio.AddRange(buffer.AsSpan(0, read).ToArray());
using var service = new TinyAsrRecognitionService();
var delayed = 0;
string? failure = null;
var transcript = new List<string>();
service.TextReceived += (_, update) =>
{
    if (update.Kind == "language" && Interlocked.Exchange(ref delayed, 1) == 0) Thread.Sleep(1800);
    if (update.Kind == "commit") transcript.Add(update.Text);
};
service.ErrorReceived += (_, message) => failure = message;
await service.StartAsync(root, "auto", 2, 1, true);
var watch = Stopwatch.StartNew();
for (var at = 0; at < audio.Count; at += 160)
{
    var count = Math.Min(160, audio.Count - at);
    var wait = (at + count) / 16000d - watch.Elapsed.TotalSeconds;
    if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait));
    var pcm = new byte[count * 2];
    for (var i = 0; i < count; i++)
    {
        var sample = (short)(Math.Clamp(audio[at + i], -1, 1) * short.MaxValue);
        pcm[2 * i] = (byte)sample; pcm[2 * i + 1] = (byte)(sample >> 8);
    }
    service.AddPcm(pcm);
}
await service.StopAsync().WaitAsync(TimeSpan.FromSeconds(20));
Check(failure == null, failure ?? "Recognition failed.");
Check(delayed == 1 && string.Join(" ", transcript).Contains("satellite", StringComparison.OrdinalIgnoreCase),
    "The busy worker did not recover and finalize the complete phrase.");
Console.WriteLine("PASS: real TinyASR survives a 1.8s busy worker with 10ms capture packets, catches up and finalizes.");
AppLogger.Shutdown();
var serviceLog = Directory.GetFiles(AppLogger.LogDirectory!, "livecaptioner-*.log")
    .OrderByDescending(File.GetLastWriteTimeUtc).First();
var diagnostics = File.ReadAllText(serviceLog);
Check(diagnostics.Contains("TinyASR progress:") && diagnostics.Contains("packet=10") &&
    !diagnostics.Contains("diagnostics failed"), "The periodic native-worker diagnostics did not persist successfully.");
Console.WriteLine("PASS: progress diagnostics persisted, including capture packet size and native processing stage.");
return 0;

static void Check(bool success, string message)
{
    if (!success) throw new Exception(message);
}
