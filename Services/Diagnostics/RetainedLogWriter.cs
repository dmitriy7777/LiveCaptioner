using System.IO;
using System.Text;

namespace LiveCaptioner.Services.Diagnostics;

public sealed record LogRetentionOptions(int Days = 7, int MaximumFiles = 30,
    long MaximumTotalBytes = 20 * 1024 * 1024, long SegmentBytes = 2 * 1024 * 1024);

/// <summary>Append-only session segments, retained after exit with bounded age/count/size.</summary>
public sealed class RetainedLogWriter
{
    private readonly object _sync = new();
    private readonly LogRetentionOptions _options;
    private readonly string _session = $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}-{Guid.NewGuid():N}";
    private int _segment;
    private long _length;
    private DateTime _lastPrune = DateTime.MinValue;
    public string DirectoryPath { get; }
    public string CurrentFilePath { get; private set; }

    public RetainedLogWriter(string directory, LogRetentionOptions? options = null)
    {
        DirectoryPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        _options = options ?? new();
        if (_options.Days < 1 || _options.MaximumFiles < 1 || _options.SegmentBytes < 1 ||
            _options.MaximumTotalBytes < _options.SegmentBytes) throw new ArgumentOutOfRangeException(nameof(options));
        Directory.CreateDirectory(DirectoryPath);
        CurrentFilePath = NewSegmentPath();
        File.WriteAllText(CurrentFilePath, "", new UTF8Encoding(false));
        Prune();
    }

    private string NewSegmentPath() => Path.Combine(DirectoryPath, $"livecaptioner-{_session}-{_segment:D3}.log");

    public void Append(string line)
    {
        lock (_sync)
        {
            // Bound even a single unusually large exception/message.
            if (line.Length > 8192) line = line[..8192] + " [message truncated]";
            var text = line + Environment.NewLine;
            var bytes = Encoding.UTF8.GetByteCount(text);
            var rotated = false;
            if (bytes > _options.SegmentBytes)
            {
                // Tiny custom limits are also supported by the deterministic retention tests.
                text = line[..Math.Min(line.Length, Math.Max(0, (int)(_options.SegmentBytes / 4) - 2))] + Environment.NewLine;
                bytes = Encoding.UTF8.GetByteCount(text);
            }
            if (_length + bytes > _options.SegmentBytes)
            {
                _segment++;
                CurrentFilePath = NewSegmentPath();
                _length = 0;
                rotated = true;
            }
            File.AppendAllText(CurrentFilePath, text, new UTF8Encoding(false));
            _length += bytes;
            if (DateTime.UtcNow - _lastPrune > TimeSpan.FromMinutes(5) || rotated) Prune();
        }
    }

    public void Prune()
    {
        lock (_sync)
        {
            _lastPrune = DateTime.UtcNow;
            var files = new DirectoryInfo(DirectoryPath).GetFiles("livecaptioner-*.log", SearchOption.TopDirectoryOnly)
                .OrderByDescending(x => string.Equals(x.FullName, CurrentFilePath, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(x => x.LastWriteTimeUtc).ToArray();
            long retainedBytes = 0;
            var retainedCount = 0;
            // Reserve room for the active segment to grow between cleanup passes.
            var reservedGrowth = Math.Max(0, _options.SegmentBytes - _length);
            foreach (var file in files)
            {
                var active = string.Equals(file.FullName, CurrentFilePath, StringComparison.OrdinalIgnoreCase);
                var expired = file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-_options.Days);
                var overLimit = retainedCount >= _options.MaximumFiles ||
                    retainedBytes + file.Length + reservedGrowth > _options.MaximumTotalBytes;
                if (!active && (expired || overLimit))
                {
                    // Only our named files directly inside the known log directory are eligible.
                    if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(file.FullName)), DirectoryPath, StringComparison.OrdinalIgnoreCase)) continue;
                    try { file.Delete(); continue; }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                retainedCount++;
                retainedBytes += file.Length;
            }
        }
    }
}
