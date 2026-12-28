using System.Diagnostics;
using LiveCaptioner.Services.Audio;
using LiveCaptioner.Services.Diagnostics;

namespace LiveCaptioner.Services.Speech;

/// <summary>Runs every call for a native session on one worker, including shutdown and disposal.</summary>
public sealed class TinyAsrRecognitionService : IDisposable
{
    private readonly PcmAudioQueue _audio = new(TinyAsrSession.SampleRate, 6);
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _worker;
    private int _accepting;
    private int _disposed;
    private Timer? _diagnosticsTimer;
    private long _receivedSamples, _processedSamples, _receivedPackets, _processedPackets;
    private long _lastPacketAt, _lastProcessedAt, _lastTextAt, _stageStartedAt;
    private string _stage = "not-started";
    private byte[] _latestPcm = [];
    private int _running;
    private bool _reportedLag;
    private SpeakerDetectionOptions? _speakerOptions;

    public event EventHandler<TinyAsrUpdate>? TextReceived;
    public event EventHandler<string>? ErrorReceived;
    public event EventHandler<string>? StatusReceived;
    public event EventHandler<SpeakerTurn>? SpeakerTurnReceived;
    public event EventHandler<string>? SpeakerStatusReceived;

    public async Task StartAsync(string root, string language, int threads, int beam, bool lowCpu,
        SpeakerDetectionOptions? speakers = null)
    {
        if (_worker != null) throw new InvalidOperationException("TinyASR has already started.");
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        AppLogger.Initialize(root);
        _speakerOptions = speakers;
        SetStage("model-load");
        Volatile.Write(ref _running, 1);
        _diagnosticsTimer = new Timer(_ => LogProgress(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _worker = Task.Factory.StartNew(() => Run(root, language, threads, beam, lowCpu, ready),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await ready.Task;
    }

    public void AddPcm(byte[] pcm16)
    {
        if (Volatile.Read(ref _accepting) == 0 || pcm16.Length == 0) return;
        if (pcm16.Length % 2 != 0)
        {
            FailInput("TinyASR received an incomplete PCM16 sample.");
            return;
        }
        Interlocked.Increment(ref _receivedPackets);
        Interlocked.Add(ref _receivedSamples, pcm16.Length / 2);
        Interlocked.Exchange(ref _lastPacketAt, Stopwatch.GetTimestamp());
        Volatile.Write(ref _latestPcm, pcm16);
        if (!_audio.TryWrite(pcm16))
        {
            if (Volatile.Read(ref _accepting) == 0) return;
            var seconds = _audio.QueuedSamples / (double)TinyAsrSession.SampleRate;
            AppLogger.Warn($"TinyASR queue limit reached: queued={seconds:0.000}s, packets={_audio.QueuedPackets}, incoming={pcm16.Length / 32d:0.0}ms, stage={Volatile.Read(ref _stage)}.");
            FailInput($"TinyASR stopped: audio buffer reached its 6-second limit ({seconds:0.0}s queued). Select Fast mode or restart after reducing CPU load.");
        }
    }

    private void FailInput(string message)
    {
        if (Interlocked.Exchange(ref _accepting, 0) == 0) return;
        _audio.Complete();
        ErrorReceived?.Invoke(this, message);
    }

    public async Task StopAsync()
    {
        Interlocked.Exchange(ref _accepting, 0);
        _audio.Complete();
        AppLogger.Info($"TinyASR Stop requested: queued={_audio.QueuedSamples / 16000d:0.000}s, stage={Volatile.Read(ref _stage)}.");
        if (_worker != null) await _worker;
    }

    private void Run(string root, string language, int threads, int beam, bool lowCpu, TaskCompletionSource ready)
    {
        OnlineSpeakerDiarizer? diarizer = null;
        try
        {
            using var automatic = language == "auto"
                ? new TinyAsrAutoSession(root, threads, beam, lowCpu, onUpdate: PublishUpdate, onStage: SetStage) : null;
            using var session = automatic == null ? new TinyAsrSession(root, language, threads, beam, lowCpu) : null;
            if (_speakerOptions != null)
            {
                try
                {
                    SetStage("speaker-model-load");
                    diarizer = new(root, _speakerOptions, turn => SpeakerTurnReceived?.Invoke(this, turn));
                    SpeakerStatusReceived?.Invoke(this, "Local speaker detection active; labels may be refined after a few seconds.");
                }
                catch (Exception ex)
                {
                    AppLogger.Error("Speaker detection unavailable; continuing TinyASR without speaker labels.", ex);
                    SpeakerStatusReceived?.Invoke(this, "Speaker detection unavailable. Run Tools/Setup-SpeakerModel.ps1. Recognition continues.");
                }
            }
            _shutdown.Token.ThrowIfCancellationRequested();
            Volatile.Write(ref _accepting, 1);
            ready.TrySetResult();
            AppLogger.Info($"TinyASR worker ready: mode={language}, threads={threads}, beam={beam}, queue=6s (duration-based).");
            while (WaitForAudio())
            {
                while (_audio.TryRead(out var pcm))
                {
                    _shutdown.Token.ThrowIfCancellationRequested();
                    SetStage("pcm-conversion");
                    var samples = new float[pcm.Length / 2];
                    for (var i = 0; i < samples.Length; i++)
                        samples[i] = (short)(pcm[2 * i] | pcm[2 * i + 1] << 8) / 32768f;
                    var started = Stopwatch.GetTimestamp();
                    if (diarizer != null)
                    {
                        try { SetStage("speaker-embedding"); diarizer.Push(samples); }
                        catch (Exception ex)
                        {
                            AppLogger.Error("Speaker detection failed; continuing transcription.", ex);
                            diarizer.Dispose(); diarizer = null;
                            SpeakerTurnReceived?.Invoke(this, new(Interlocked.Read(ref _processedSamples) / 16000d, 0));
                            SpeakerStatusReceived?.Invoke(this, "Speaker detection stopped; see Open logs. Transcription continues.");
                        }
                    }
                    SetStage(automatic != null ? "auto-push" : "asr-stream");
                    if (automatic != null) automatic.Push(samples);
                    else Publish(session!.Push(samples));
                    Interlocked.Increment(ref _processedPackets);
                    Interlocked.Add(ref _processedSamples, samples.Length);
                    Interlocked.Exchange(ref _lastProcessedAt, Stopwatch.GetTimestamp());
                    var elapsed = Stopwatch.GetElapsedTime(started);
                    if (elapsed.TotalSeconds >= 1)
                        AppLogger.Warn($"TinyASR slow processing: wall={elapsed.TotalSeconds:0.000}s, input={samples.Length / 16000d:0.000}s, lastStage={Volatile.Read(ref _stage)}, queued={_audio.QueuedSamples / 16000d:0.000}s.");
                }
            }
            _shutdown.Token.ThrowIfCancellationRequested();
            SetStage("finalizing");
            if (diarizer != null)
            {
                try { diarizer.Finish(); }
                catch (Exception ex)
                {
                    AppLogger.Error("Speaker finalization failed; still finalizing the transcript.", ex);
                    SpeakerStatusReceived?.Invoke(this, "Speaker finalization failed; see Open logs.");
                }
            }
            if (automatic != null) automatic.Finish();
            else Publish(session!.Finish());
        }
        catch (OperationCanceledException)
        {
            AppLogger.Info($"TinyASR worker cancelled at stage={Volatile.Read(ref _stage)}.");
            ready.TrySetCanceled();
        }
        catch (Exception ex)
        {
            AppLogger.Error($"TinyASR worker failed at stage={Volatile.Read(ref _stage)}.", ex);
            // Startup is reported to the awaiting UI; later failures use the event.
            if (!ready.TrySetException(ex)) ErrorReceived?.Invoke(this, ex.Message);
        }
        finally
        {
            diarizer?.Dispose();
            Interlocked.Exchange(ref _accepting, 0);
            Volatile.Write(ref _running, 0);
            _diagnosticsTimer?.Dispose();
            AppLogger.Info($"TinyASR worker exited: received={Interlocked.Read(ref _receivedSamples) / 16000d:0.000}s, processed={Interlocked.Read(ref _processedSamples) / 16000d:0.000}s, queued={_audio.QueuedSamples / 16000d:0.000}s.");
        }
    }

    private bool WaitForAudio()
    {
        SetStage("waiting-audio");
        return _audio.WaitToReadAsync(_shutdown.Token).AsTask().GetAwaiter().GetResult();
    }

    private void SetStage(string stage)
    {
        Volatile.Write(ref _stage, stage);
        Interlocked.Exchange(ref _stageStartedAt, Stopwatch.GetTimestamp());
    }

    private static double Age(long timestamp) => timestamp == 0 ? -1 : Stopwatch.GetElapsedTime(timestamp).TotalSeconds;

    private void LogProgress()
    {
        if (Volatile.Read(ref _running) == 0) return;
        try
        {
            var queue = _audio.QueuedSamples / 16000d;
            var stage = Volatile.Read(ref _stage);
            var stageAge = Age(Interlocked.Read(ref _stageStartedAt));
            var pcm = Volatile.Read(ref _latestPcm);
            var sum = 0d;
            for (var i = 0; i + 1 < pcm.Length; i += 2)
            {
                var sample = (short)(pcm[i] | pcm[i + 1] << 8) / 32768d;
                sum += sample * sample;
            }
            var rms = pcm.Length == 0 ? 0 : Math.Sqrt(sum / (pcm.Length / 2));
            AppLogger.Info($"TinyASR progress: received={Interlocked.Read(ref _receivedSamples) / 16000d:0.000}s/{Interlocked.Read(ref _receivedPackets)} packets, processed={Interlocked.Read(ref _processedSamples) / 16000d:0.000}s/{Interlocked.Read(ref _processedPackets)} packets, queued={queue:0.000}s/{_audio.QueuedPackets} packets, lastInput={Age(Interlocked.Read(ref _lastPacketAt)):0.0}s ago, lastProcessed={Age(Interlocked.Read(ref _lastProcessedAt)):0.0}s ago, lastText={Age(Interlocked.Read(ref _lastTextAt)):0.0}s ago, stage={stage}, stageAge={stageAge:0.000}s, packet={pcm.Length / 32d:0.0}ms, rms={rms:0.0000}.");
            if (queue >= 1 || (stage != "waiting-audio" && stageAge >= 5))
            {
                _reportedLag = true;
                StatusReceived?.Invoke(this, $"TinyASR is catching up: {queue:0.0} seconds of audio buffered.");
            }
            else if (_reportedLag)
            {
                _reportedLag = false;
                StatusReceived?.Invoke(this, "TinyASR is listening.");
            }
        }
        catch (Exception ex) { AppLogger.Warn("TinyASR diagnostics failed: " + ex.Message); }
    }

    private void Publish(IReadOnlyList<TinyAsrUpdate> updates)
    {
        foreach (var update in updates) PublishUpdate(update);
    }

    private void PublishUpdate(TinyAsrUpdate update)
    {
        if (update.Kind is "partial" or "commit" && update.Text.Length > 0)
            Interlocked.Exchange(ref _lastTextAt, Stopwatch.GetTimestamp());
        TextReceived?.Invoke(this, update);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Interlocked.Exchange(ref _accepting, 0);
        _diagnosticsTimer?.Dispose();
        AppLogger.Info($"TinyASR Dispose requested: stage={Volatile.Read(ref _stage)}, queued={_audio.QueuedSamples / 16000d:0.000}s.");
        _shutdown.Cancel();
        _audio.Complete();
        if (_worker != null)
            _ = _worker.ContinueWith(_ => _shutdown.Dispose(), TaskScheduler.Default);
        else
            _shutdown.Dispose();
    }
}
