using System.Diagnostics;
using LiveCaptioner.Services.Diagnostics;

namespace LiveCaptioner.Services.Speech;

/// <summary>Two-second voice windows, one-second hops. No waveform/voice profiles are saved.</summary>
public sealed class OnlineSpeakerDiarizer : IDisposable
{
    private const int Rate = 16000;
    private readonly SpeakerEmbeddingModel _model;
    private readonly TinyLidDetector _vad;
    private readonly SpeakerClustering _clusters;
    private readonly Action<SpeakerTurn> _onTurn;
    private readonly List<float> _window = new(Rate * 2);
    private readonly List<float> _history = new(Rate * 8);
    private long _samples;
    private int _fresh;
    private long _lastProbe;
    private double _computeSeconds;
    private int _probes;

    public OnlineSpeakerDiarizer(string root, SpeakerDetectionOptions options, Action<SpeakerTurn> onTurn)
    {
        _clusters = new(options.MatchThreshold);
        _onTurn = onTurn;
        _model = new(root);
        try { _vad = new(root, 1); }
        catch { _model.Dispose(); throw; }
    }

    public void Push(float[] samples)
    {
        // Packet size must not change analysis cadence or allocate an unbounded buffer.
        for (var at = 0; at < samples.Length; at += Rate / 10)
        {
            var count = Math.Min(Rate / 10, samples.Length - at);
            _window.AddRange(samples.AsSpan(at, count).ToArray());
            _history.AddRange(samples.AsSpan(at, count).ToArray());
            if (_history.Count > Rate * 8) _history.RemoveRange(0, _history.Count - Rate * 8);
            _samples += count;
            _fresh += count;
            if (_window.Count > Rate * 2) _window.RemoveRange(0, _window.Count - Rate * 2);
            if (_window.Count >= Rate * 2 && _fresh >= Rate)
            {
                Probe();
                _fresh = 0;
            }
        }
    }

    public void Finish()
    {
        if (_samples - _lastProbe >= Rate / 2 && _window.Count >= Rate) Probe();
        AppLogger.Info($"Speaker detection finished: speakers={_clusters.SpeakerCount}, probes={_probes}, compute={_computeSeconds:0.000}s, audio={_samples / 16000d:0.000}s.");
    }

    private void Probe()
    {
        _lastProbe = _samples;
        var watch = Stopwatch.StartNew();
        var speech = _vad.ExtractSpeech(_window.ToArray());
        // A fragment of one word is too unstable to enroll a lasting voice identity.
        if (speech.Length < Rate * 12 / 10)
        {
            _computeSeconds += watch.Elapsed.TotalSeconds;
            return;
        }
        var embedding = _model.Extract(speech);
        var previous = _clusters.CurrentSpeakerId;
        var turn = _clusters.Observe(embedding, Math.Max(0, (_samples - _window.Count) / (double)Rate));
        if (turn is { SpeakerId: > 0 } && previous > 0 && previous != turn.SpeakerId)
        {
            try
            {
                var refinement = Stopwatch.StartNew();
                var refined = SpeakerBoundaryRefiner.Refine(turn.StartSeconds,
                    (_samples - _history.Count) / (double)Rate, _history.ToArray(),
                    _vad.ExtractSpeech, _model.Extract, _clusters.Similarity, previous, turn.SpeakerId);
                AppLogger.Info($"Speaker boundary refined: previous={previous}, next={turn.SpeakerId}, coarse={turn.StartSeconds:0.000}s, refined={refined:0.000}s, wall={refinement.Elapsed.TotalSeconds:0.000}s.");
                turn = turn with { StartSeconds = refined };
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Speaker boundary refinement skipped; retaining the coarse boundary: " + ex.Message);
            }
        }
        _probes++;
        _computeSeconds += watch.Elapsed.TotalSeconds;
        if (turn != null)
        {
            AppLogger.Info($"Speaker turn: at={turn.StartSeconds:0.00}s, speaker={turn.SpeakerId}, known={_clusters.SpeakerCount}.");
            _onTurn(turn);
        }
    }

    public void Dispose() { _vad.Dispose(); _model.Dispose(); }
}
