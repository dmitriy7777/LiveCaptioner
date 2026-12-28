using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LiveCaptioner.Services.Speech;

public sealed record TinyLidResult(string Language, float Confidence);

/// <summary>Single-worker TinyLID + Silero VAD. Detects only English, Russian and Ukrainian.</summary>
public sealed class TinyLidDetector : IDisposable
{
    private IntPtr _model;
    private float[] _speechScratch = [];
    public static string ModelPath(string root) => Path.Combine(root, "Models", "TinyASR", "tinylid.bin");
    public static bool IsReady(string root) => File.Exists(ModelPath(root));

    public TinyLidDetector(string root, int threads = 2)
    {
        TinyAsrNative.Initialize(root);
        var bytes = File.ReadAllBytes(ModelPath(root));
        _model = TinyAsrNative.LidLoad(bytes, (nuint)bytes.Length);
        if (_model == IntPtr.Zero) throw new InvalidDataException("Could not load the TinyLID model. Run Tools/Setup-TinyAsr.ps1.");
        try
        {
            var vad = File.ReadAllBytes(TinyAsrSession.VadPath(root));
            if (TinyAsrNative.LidSetVad(_model, vad, (nuint)vad.Length) != 0)
                throw new InvalidDataException("Could not load Silero VAD for TinyLID.");
            TinyAsrNative.LidSetThreads(_model, (uint)Math.Clamp(threads, 1, 8));
        }
        catch { Dispose(); throw; }
    }

    public int SpeechSampleCount(float[] samples)
    {
        ObjectDisposedException.ThrowIf(_model == IntPtr.Zero, this);
        if (samples.Length == 0) return 0;
        if (_speechScratch.Length < samples.Length) _speechScratch = new float[samples.Length];
        var count = TinyAsrNative.LidSpeech(_model, samples, (nuint)samples.Length, _speechScratch);
        if (count < 0) throw new InvalidOperationException("TinyLID voice activity detection failed.");
        return checked((int)count);
    }

    public float[] ExtractSpeech(float[] samples)
    {
        var count = SpeechSampleCount(samples);
        return _speechScratch.AsSpan(0, count).ToArray();
    }

    public TinyLidResult? Detect(float[] samples)
    {
        ObjectDisposedException.ThrowIf(_model == IntPtr.Zero, this);
        if (samples.Length == 0) return null;
        var code = new byte[32];
        var status = TinyAsrNative.LidDetect(_model, samples, (nuint)samples.Length, "en,ru,uk", code,
            (nuint)code.Length, out var confidence);
        if (status < 0) throw new InvalidOperationException("TinyLID language detection failed.");
        if (status == 0) return null; // Silence/no speech; never silently default to English.
        var end = Array.IndexOf(code, (byte)0);
        var language = Encoding.UTF8.GetString(code, 0, end < 0 ? code.Length : end);
        if (!TinyAsrSession.SupportsLanguage(language)) throw new InvalidDataException("Unexpected TinyLID language code.");
        return new(language, confidence);
    }

    public void Dispose()
    {
        if (_model != IntPtr.Zero) TinyAsrNative.LidFree(_model);
        _model = IntPtr.Zero;
    }
}

internal static partial class TinyAsrNative
{
    [DllImport(Name, EntryPoint = "tinylid_load", CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr LidLoad([In] byte[] model, nuint length);
    [DllImport(Name, EntryPoint = "tinylid_free", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void LidFree(IntPtr model);
    [DllImport(Name, EntryPoint = "tinylid_set_vad", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int LidSetVad(IntPtr model, [In] byte[] vad, nuint length);
    [DllImport(Name, EntryPoint = "tinylid_set_threads", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void LidSetThreads(IntPtr model, uint threads);
    [DllImport(Name, EntryPoint = "tinylid_speech", CallingConvention = CallingConvention.Cdecl)]
    internal static extern long LidSpeech(IntPtr model, [In] float[] samples, nuint length, [Out] float[] speech);
    [DllImport(Name, EntryPoint = "tinylid_detect", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int LidDetect(IntPtr model, [In] float[] samples, nuint length,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string candidates, [Out] byte[] language, nuint languageSize, out float confidence);
}
