using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace LiveCaptioner.Services.Speech;

public sealed record TinyAsrWord(string Text, double StartSeconds, double EndSeconds, bool Join = false);
public sealed record TinyAsrUpdate(string Kind, string Text, float Confidence = 0,
    IReadOnlyList<TinyAsrWord>? Words = null);

/// <summary>Single-threaded owner of a TinyASR model and live session. Audio is 16 kHz mono float.</summary>
public sealed class TinyAsrSession : IDisposable
{
    public const int SampleRate = 16000;
    private IntPtr _models;
    private IntPtr _session;
    // Keep the delegate alive for the complete native session lifetime.
    private readonly TinyAsrNative.Clock _clock = () => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
    private bool _finished;
    private readonly uint _beam;
    private readonly int _lowCpu;
    public bool UtteranceEnded { get; private set; }

    public static string ModelPath(string root) => Path.Combine(root, "Models", "TinyASR", "en-ru-uk.tzf");
    public static string VadPath(string root) => Path.Combine(root, "Models", "TinyASR", "silero_vad.onnx");
    public static string LibraryPath(string root) => Path.Combine(root, "Tools", "tinyasr", "tinyasr.dll");
    public static bool IsReady(string root) => File.Exists(ModelPath(root)) && File.Exists(VadPath(root)) &&
        (File.Exists(LibraryPath(root)) || File.Exists(Path.Combine(AppContext.BaseDirectory, "tinyasr.dll")));
    public static bool SupportsLanguage(string language) => language is "en" or "ru" or "uk";

    public TinyAsrSession(string root, string language, int threads = 2, int beam = 4, bool lowCpu = true)
        : this(root, language, threads, beam, lowCpu, deferLanguage: false)
    {
    }

    internal static TinyAsrSession LoadForAuto(string root, int threads, int beam, bool lowCpu) =>
        new(root, null, threads, beam, lowCpu, deferLanguage: true);

    private TinyAsrSession(string root, string? language, int threads, int beam, bool lowCpu, bool deferLanguage)
    {
        if (!deferLanguage && !SupportsLanguage(language!))
            throw new ArgumentException("TinyASR needs an explicit language: en, ru or uk. Auto is not supported.", nameof(language));
        if (!Environment.Is64BitProcess)
            throw new PlatformNotSupportedException("TinyASR requires the 64-bit build of LiveCaptioner.");
        TinyAsrNative.Initialize(root);
        if (TinyAsrNative.Version() != 10)
            throw new NotSupportedException("This adapter requires TinyASR C API version 10. Run Tools/Setup-TinyAsr.ps1.");
        var error = new byte[2048];
        _beam = (uint)Math.Clamp(beam, 1, 8);
        _lowCpu = lowCpu ? 1 : 0;
        try
        {
            _models = TinyAsrNative.LoadFile(ModelPath(root), VadPath(root), error, (nuint)error.Length);
            if (_models == IntPtr.Zero)
                throw new InvalidOperationException("TinyASR model: " + ReadError(error));
            TinyAsrNative.SetThreads(_models, (uint)Math.Clamp(threads, 1, 8));
            if (!deferLanguage) Restart(language!);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Start a new utterance without reloading model weights. Finish the old utterance first.</summary>
    public void Restart(string language)
    {
        ObjectDisposedException.ThrowIf(_models == IntPtr.Zero, this);
        if (!SupportsLanguage(language)) throw new ArgumentException("Select en, ru or uk.", nameof(language));
        if (_session != IntPtr.Zero && !_finished) throw new InvalidOperationException("Finish the previous utterance before restarting.");
        if (_session != IntPtr.Zero) TinyAsrNative.FreeSession(_session);
        _session = IntPtr.Zero;
        var error = new byte[2048];
        _session = TinyAsrNative.NewSession(_models, language, _clock, _beam, _lowCpu, error, (nuint)error.Length);
        if (_session == IntPtr.Zero) throw new InvalidOperationException("TinyASR session: " + ReadError(error));
        _finished = false;
        UtteranceEnded = false;
    }

    public IReadOnlyList<TinyAsrUpdate> Push(float[] samples)
    {
        ObjectDisposedException.ThrowIf(_session == IntPtr.Zero, this);
        if (_finished) throw new InvalidOperationException("The TinyASR session has already finished.");
        UtteranceEnded = false;
        return ParseEvents(TinyAsrNative.Push(_session, samples, (nuint)samples.Length));
    }

    public IReadOnlyList<TinyAsrUpdate> Finish()
    {
        ObjectDisposedException.ThrowIf(_session == IntPtr.Zero, this);
        if (_finished) return Array.Empty<TinyAsrUpdate>();
        _finished = true;
        return ParseEvents(TinyAsrNative.Finish(_session));
    }

    private IReadOnlyList<TinyAsrUpdate> ParseEvents(IntPtr json)
    {
        // Native owns the UTF-8 string until the next call: copy and parse it immediately.
        var text = Marshal.PtrToStringUTF8(json) ?? throw new InvalidOperationException("TinyASR returned no result.");
        using var document = JsonDocument.Parse(text);
        var updates = new List<TinyAsrUpdate>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var kind = item.GetProperty("type").GetString();
            switch (kind)
            {
                case "eou":
                    if (item.GetProperty("p").GetSingle() > 0.5f) UtteranceEnded = true;
                    break;
                case "commit":
                    var committed = ReadTimedWords(item.GetProperty("words"));
                    updates.Add(new("commit", ReadWords(item.GetProperty("words")), Words: committed));
                    break;
                case "partial":
                    var words = new StringBuilder();
                    AppendWords(words, item.GetProperty("open"));
                    AppendWords(words, item.GetProperty("tail"));
                    var partial = ReadTimedWords(item.GetProperty("open"))
                        .Concat(ReadTimedWords(item.GetProperty("tail"))).ToArray();
                    updates.Add(new("partial", words.ToString(), Words: partial));
                    break;
                case "replace":
                    // tinypar is deliberately not loaded: replacement of already saved paragraphs is not expected.
                    throw new NotSupportedException("Unexpected TinyASR paragraph replacement event.");
            }
        }
        return updates;
    }

    private static string ReadWords(JsonElement words)
    {
        var text = new StringBuilder();
        AppendWords(text, words);
        return text.ToString();
    }

    private static TinyAsrWord[] ReadTimedWords(JsonElement words) => words.EnumerateArray().Select(word =>
        new TinyAsrWord(word.GetProperty("text").GetString() ?? "",
            word.GetProperty("start").GetDouble(), word.GetProperty("end").GetDouble(),
            word.TryGetProperty("join", out var join) && join.GetBoolean())).ToArray();

    private static void AppendWords(StringBuilder text, JsonElement words)
    {
        foreach (var word in words.EnumerateArray())
        {
            var value = word.GetProperty("text").GetString();
            if (string.IsNullOrEmpty(value)) continue;
            var join = word.TryGetProperty("join", out var property) && property.GetBoolean();
            if (text.Length > 0 && !join) text.Append(' ');
            text.Append(value);
        }
    }

    private static string ReadError(byte[] bytes)
    {
        var end = Array.IndexOf(bytes, (byte)0);
        return Encoding.UTF8.GetString(bytes, 0, end < 0 ? bytes.Length : end);
    }

    public void Dispose()
    {
        if (_session != IntPtr.Zero) TinyAsrNative.FreeSession(_session);
        _session = IntPtr.Zero;
        if (_models != IntPtr.Zero) TinyAsrNative.Free(_models);
        _models = IntPtr.Zero;
        GC.KeepAlive(_clock);
    }
}

internal static partial class TinyAsrNative
{
    private const string Name = "livecaptioner_tinyasr";
    private static readonly object Sync = new();
    private static IntPtr _library;

    static TinyAsrNative() => NativeLibrary.SetDllImportResolver(typeof(TinyAsrNative).Assembly,
        (name, _, _) => name == Name ? _library : IntPtr.Zero);

    internal static void Initialize(string root)
    {
        lock (Sync)
        {
            if (_library != IntPtr.Zero) return;
            var path = TinyAsrSession.LibraryPath(root);
            if (!File.Exists(path)) path = Path.Combine(AppContext.BaseDirectory, "tinyasr.dll");
            if (!File.Exists(path))
                throw new FileNotFoundException("TinyASR is not installed. Run Tools/Setup-TinyAsr.ps1.", path);
            _library = NativeLibrary.Load(path);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate double Clock();

    [DllImport(Name, EntryPoint = "tinyasr_version", CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint Version();
    [DllImport(Name, EntryPoint = "tinyasr_load_file", CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr LoadFile([MarshalAs(UnmanagedType.LPUTF8Str)] string asr,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string vad, [Out] byte[] error, nuint size);
    [DllImport(Name, EntryPoint = "tinyasr_set_threads", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void SetThreads(IntPtr models, uint threads);
    [DllImport(Name, EntryPoint = "tinyasr_session_new", CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr NewSession(IntPtr models, [MarshalAs(UnmanagedType.LPUTF8Str)] string language,
        Clock clock, uint beam, int lowCpu, [Out] byte[] error, nuint size);
    [DllImport(Name, EntryPoint = "tinyasr_session_push", CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr Push(IntPtr session, [In] float[] samples, nuint count);
    [DllImport(Name, EntryPoint = "tinyasr_session_finish", CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr Finish(IntPtr session);
    [DllImport(Name, EntryPoint = "tinyasr_session_free", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void FreeSession(IntPtr session);
    [DllImport(Name, EntryPoint = "tinyasr_free", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void Free(IntPtr models);
}
