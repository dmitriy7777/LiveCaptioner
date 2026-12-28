using System.Threading.Channels;

namespace LiveCaptioner.Services.Audio;

/// <summary>Bounds queued PCM16 by audio duration, independently of capture packet size.</summary>
public sealed class PcmAudioQueue
{
    private readonly Channel<byte[]> _channel = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false
    });
    private int _queuedSamples;
    private int _queuedPackets;
    public int MaximumSamples { get; }
    public int QueuedSamples => Volatile.Read(ref _queuedSamples);
    public int QueuedPackets => Volatile.Read(ref _queuedPackets);

    public PcmAudioQueue(int sampleRate, int maximumSeconds)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (maximumSeconds <= 0) throw new ArgumentOutOfRangeException(nameof(maximumSeconds));
        MaximumSamples = checked(sampleRate * maximumSeconds);
        if (MaximumSamples <= 0) throw new ArgumentOutOfRangeException(nameof(maximumSeconds));
    }

    public bool TryWrite(byte[] pcm)
    {
        if (pcm.Length == 0 || pcm.Length % 2 != 0) throw new ArgumentException("Expected complete PCM16 samples.", nameof(pcm));
        var count = pcm.Length / 2;
        // Every packet has at least one sample: this also bounds packet overhead, not just PCM bytes.
        if (Interlocked.Add(ref _queuedSamples, count) > MaximumSamples)
        {
            Interlocked.Add(ref _queuedSamples, -count);
            return false;
        }
        Interlocked.Increment(ref _queuedPackets);
        if (!_channel.Writer.TryWrite(pcm))
        {
            Interlocked.Decrement(ref _queuedPackets);
            Interlocked.Add(ref _queuedSamples, -count);
            return false;
        }
        return true;
    }

    public bool TryRead(out byte[] pcm)
    {
        if (_channel.Reader.TryRead(out var item))
        {
            pcm = item;
            Interlocked.Decrement(ref _queuedPackets);
            Interlocked.Add(ref _queuedSamples, -(item.Length / 2));
            return true;
        }
        pcm = Array.Empty<byte>();
        return false;
    }

    public ValueTask<bool> WaitToReadAsync(CancellationToken token) => _channel.Reader.WaitToReadAsync(token);
    public void Complete() => _channel.Writer.TryComplete();
}
