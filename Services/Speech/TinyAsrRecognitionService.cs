using System.Threading.Channels;

namespace LiveCaptioner.Services.Speech;

/// <summary>Runs every call for a native session on one worker, including shutdown and disposal.</summary>
public sealed class TinyAsrRecognitionService : IDisposable
{
    private readonly Channel<byte[]> _audio = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(128)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.Wait
    });
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _worker;
    private int _queuedSamples;
    private int _accepting;
    private int _disposed;

    public event EventHandler<TinyAsrUpdate>? TextReceived;
    public event EventHandler<string>? ErrorReceived;

    public async Task StartAsync(string root, string language, int threads, int beam, bool lowCpu)
    {
        if (_worker != null) throw new InvalidOperationException("TinyASR has already started.");
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _worker = Task.Factory.StartNew(() => Run(root, language, threads, beam, lowCpu, ready),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await ready.Task;
    }

    public void AddPcm(byte[] pcm16)
    {
        if (Volatile.Read(ref _accepting) == 0 || pcm16.Length == 0) return;
        var count = pcm16.Length / 2;
        // Cap by audio duration as well as packet count. Never silently drop audio or grow an unlimited backlog.
        if (Interlocked.Add(ref _queuedSamples, count) > TinyAsrSession.SampleRate * 6 || !_audio.Writer.TryWrite(pcm16))
        {
            Interlocked.Add(ref _queuedSamples, -count);
            if (Interlocked.Exchange(ref _accepting, 0) != 0)
            {
                _audio.Writer.TryComplete();
                ErrorReceived?.Invoke(this, "TinyASR is falling behind (over 6 seconds of queued audio). Try Fast mode or fewer CPU threads.");
            }
        }
    }

    public async Task StopAsync()
    {
        Interlocked.Exchange(ref _accepting, 0);
        _audio.Writer.TryComplete();
        if (_worker != null) await _worker;
    }

    private void Run(string root, string language, int threads, int beam, bool lowCpu, TaskCompletionSource ready)
    {
        try
        {
            using var automatic = language == "auto"
                ? new TinyAsrAutoSession(root, threads, beam, lowCpu, onUpdate: PublishUpdate) : null;
            using var session = automatic == null ? new TinyAsrSession(root, language, threads, beam, lowCpu) : null;
            _shutdown.Token.ThrowIfCancellationRequested();
            Volatile.Write(ref _accepting, 1);
            ready.TrySetResult();
            while (_audio.Reader.WaitToReadAsync(_shutdown.Token).AsTask().GetAwaiter().GetResult())
            {
                while (_audio.Reader.TryRead(out var pcm))
                {
                    _shutdown.Token.ThrowIfCancellationRequested();
                    Interlocked.Add(ref _queuedSamples, -(pcm.Length / 2));
                    var samples = new float[pcm.Length / 2];
                    for (var i = 0; i < samples.Length; i++)
                        samples[i] = (short)(pcm[2 * i] | pcm[2 * i + 1] << 8) / 32768f;
                    if (automatic != null) automatic.Push(samples); // Callback emits during buffered replay, exactly once.
                    else Publish(session!.Push(samples));
                }
            }
            _shutdown.Token.ThrowIfCancellationRequested();
            if (automatic != null) automatic.Finish();
            else Publish(session!.Finish());
        }
        catch (OperationCanceledException)
        {
            ready.TrySetCanceled();
        }
        catch (Exception ex)
        {
            // Startup is reported to the awaiting UI; later failures use the event.
            if (!ready.TrySetException(ex)) ErrorReceived?.Invoke(this, ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _accepting, 0);
        }
    }

    private void Publish(IReadOnlyList<TinyAsrUpdate> updates)
    {
        foreach (var update in updates) PublishUpdate(update);
    }

    private void PublishUpdate(TinyAsrUpdate update) => TextReceived?.Invoke(this, update);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Interlocked.Exchange(ref _accepting, 0);
        _shutdown.Cancel();
        _audio.Writer.TryComplete();
        if (_worker != null)
            _ = _worker.ContinueWith(_ => _shutdown.Dispose(), TaskScheduler.Default);
        else
            _shutdown.Dispose();
    }
}
