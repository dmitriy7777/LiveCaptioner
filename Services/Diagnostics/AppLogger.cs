using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;

namespace LiveCaptioner.Services.Diagnostics;

public static class AppLogger
{
    private static readonly object SyncRoot = new();
    private static RetainedLogWriter? _writer;
    private static bool _initialized;
    private static readonly Channel<string> ConsoleLines = Channel.CreateBounded<string>(new BoundedChannelOptions(512)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true
    });
    public static string? LogDirectory => _writer?.DirectoryPath;

    [DllImport("kernel32.dll")]
    private static extern bool AllocConsole();

    [DllImport("kernel32.dll")]
    private static extern bool SetConsoleTitle(string lpConsoleTitle);

    public static void Initialize(string projectRoot)
    {
        lock (SyncRoot)
        {
            if (_initialized)
            {
                return;
            }

            _initialized = true;
            try { _writer = new RetainedLogWriter(Path.Combine(projectRoot, "Logs")); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try { _writer = new RetainedLogWriter(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiveCaptioner", "Logs")); }
                catch (Exception fallback) when (fallback is IOException or UnauthorizedAccessException) { }
            }

            try
            {
                AllocConsole();
                SetConsoleTitle("LiveCaptioner logs");
                Console.OutputEncoding = Encoding.UTF8;
            }
            catch
            {
                // Logging to file/debug output still works if the console cannot be created.
            }

            // A selected/paused console must never block the UI, audio callback or file logging.
            _ = Task.Run(async () =>
            {
                await foreach (var line in ConsoleLines.Reader.ReadAllAsync())
                    try { Console.WriteLine(line); } catch { }
            });

            Info("Logger initialized.");
            Info($"Log file: {_writer?.CurrentFilePath ?? "unavailable (check folder permissions)"}");
            Info("Retention: 7 days, at most 30 files / 20 MiB total; 2 MiB per segment. Logs remain after exit.");
            Info($"Process={Environment.ProcessId}, version={typeof(AppLogger).Assembly.GetName().Version}, runtime={Environment.Version}, logicalProcessors={Environment.ProcessorCount}.");
        }
    }

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? exception = null)
        => Write("ERROR", exception == null ? message : $"{message}{Environment.NewLine}{exception}");

    public static void Memory(string label)
    {
        using var process = Process.GetCurrentProcess();
        var managedMb = GC.GetTotalMemory(false) / 1024d / 1024d;
        var workingSetMb = process.WorkingSet64 / 1024d / 1024d;
        var privateMb = process.PrivateMemorySize64 / 1024d / 1024d;
        Write("MEM", $"{label}: managed={managedMb:0.0} MB, workingSet={workingSetMb:0.0} MB, private={privateMb:0.0} MB");
    }

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] [thread {Environment.CurrentManagedThreadId}] {message}";

        lock (SyncRoot)
        {
            try
            {
                _writer?.Append(line);
            }
            catch
            {
            }

            ConsoleLines.Writer.TryWrite(line);
            Debug.WriteLine(line);
        }
    }

    public static void Shutdown()
    {
        Info("Application exit; retained logs are available for later analysis.");
        try { _writer?.Prune(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
