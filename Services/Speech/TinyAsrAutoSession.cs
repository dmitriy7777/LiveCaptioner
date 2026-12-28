namespace LiveCaptioner.Services.Speech;

/// <summary>Detects each utterance before streaming it, reusing one ASR model. All calls share the audio worker.</summary>
public sealed class TinyAsrAutoSession : IDisposable
{
    private const int Rate = TinyAsrSession.SampleRate;
    private const int BlockSize = Rate / 10;
    private const int VadInterval = Rate * 4 / 10;
    private const int PreRoll = Rate * 4 / 10;
    private const int MaximumSegment = Rate * 20;
    private const int FirstProbe = Rate * 12 / 10;
    private const int StandardDetection = Rate * 24 / 10;
    private const float EarlyConfidence = 0.75f;
    private readonly TinyLidDetector _detector;
    private readonly TinyAsrSession _recognizer;
    private readonly Action<TinyAsrUpdate>? _onUpdate;
    private readonly Action<string>? _onStage;
    private readonly List<float> _pending = new();
    private readonly List<float> _vadWindow = new();
    private int _sinceVad;
    private int _segmentSamples;
    private int _nextDetection = FirstProbe;
    private string? _earlyLanguage;
    private bool _hadSpeech;
    private bool _active;
    private bool _finished;
    private long _inputSamples;
    private double _utteranceOffset;

    public TinyAsrAutoSession(string root, int threads = 2, int beam = 1, bool lowCpu = true,
        Action<TinyAsrUpdate>? onUpdate = null, Action<string>? onStage = null)
    {
        _onUpdate = onUpdate;
        _onStage = onStage;
        _onStage?.Invoke("language-model-load");
        _detector = new TinyLidDetector(root, threads);
        try
        {
            _onStage?.Invoke("asr-model-load");
            _recognizer = TinyAsrSession.LoadForAuto(root, threads, beam, lowCpu);
        }
        catch { _detector.Dispose(); throw; }
    }

    public IReadOnlyList<TinyAsrUpdate> Push(float[] samples)
    {
        if (_finished) throw new InvalidOperationException("Auto recognition has already finished.");
        var updates = new List<TinyAsrUpdate>();
        // Accept arbitrary capture packet sizes without changing pause/detection timing or buffer bounds.
        for (var offset = 0; offset < samples.Length; offset += BlockSize)
        {
            var block = samples.AsSpan(offset, Math.Min(BlockSize, samples.Length - offset)).ToArray();
            _inputSamples += block.Length;
            _vadWindow.AddRange(block);
            if (_vadWindow.Count > Rate) _vadWindow.RemoveRange(0, _vadWindow.Count - Rate);
            if (_active)
            {
                _onStage?.Invoke("asr-stream");
                Emit(updates, _recognizer.Push(block));
                _segmentSamples += block.Length;
                if (_recognizer.UtteranceEnded)
                {
                    EndUtterance(updates, carrySilence: false);
                    continue;
                }
            }
            else _pending.AddRange(block);
            _sinceVad += block.Length;
            if (_sinceVad < VadInterval || _vadWindow.Count < Rate * 8 / 10) continue;
            _sinceVad = 0;
            _onStage?.Invoke("voice-detection");
            var voiced = _detector.SpeechSampleCount(_vadWindow.ToArray()) > 0;
            _hadSpeech |= voiced;

            if (_active)
            {
                if (!voiced || _segmentSamples >= MaximumSegment)
                    EndUtterance(updates, carrySilence: !voiced);
                continue;
            }
            if (!voiced)
            {
                if (_hadSpeech)
                {
                    BeginUtterance(updates, force: true);
                    EndUtterance(updates, carrySilence: true);
                }
                else KeepPreRoll(); // Discard only confirmed leading silence, not the start of a new phrase.
            }
            else if (_pending.Count >= _nextDetection)
                BeginUtterance(updates, force: _pending.Count >= Rate * 6);
        }
        return updates;
    }

    private void BeginUtterance(List<TinyAsrUpdate> updates, bool force)
    {
        if (_pending.Count == 0) return;
        _onStage?.Invoke("language-identification");
        var detected = _detector.Detect(_pending.ToArray());
        if (detected == null)
        {
            _earlyLanguage = null;
            _nextDetection = Math.Min(StandardDetection, _pending.Count + VadInterval);
            if (_pending.Count > Rate * 8)
                throw new InvalidOperationException("Auto could not identify speech. Select en, ru or uk explicitly.");
            return;
        }
        if (!force && _pending.Count < StandardDetection)
        {
            // An early decision needs two confident probes separated by fresh audio.
            // Uncertain/contradictory openings retain the original 2.4s / 0.65 policy.
            var confirmed = detected.Confidence >= EarlyConfidence && _earlyLanguage == detected.Language;
            _earlyLanguage = detected.Confidence >= EarlyConfidence ? detected.Language : null;
            if (!confirmed)
            {
                _nextDetection = Math.Min(StandardDetection, _pending.Count + VadInterval);
                return;
            }
        }
        // Closely related languages can be ambiguous after just a word or two. Collect more before choosing.
        if (!force && detected.Confidence < 0.65f)
        {
            _nextDetection = Math.Min(Rate * 6, _pending.Count + Rate * 16 / 10);
            return;
        }
        _onStage?.Invoke("asr-restart");
        _recognizer.Restart(detected.Language);
        _utteranceOffset = (_inputSamples - _pending.Count) / (double)Rate;
        Emit(updates, [new("language", detected.Language, detected.Confidence)]);
        _segmentSamples = _pending.Count;
        // Replay EVERY buffered sample into ASR after identification. It has not been decoded previously.
        for (var offset = 0; offset < _pending.Count; offset += BlockSize)
        {
            _onStage?.Invoke("asr-buffer-replay");
            Emit(updates, _recognizer.Push(_pending.GetRange(offset, Math.Min(BlockSize, _pending.Count - offset)).ToArray()));
        }
        _pending.Clear();
        _active = true;
    }

    private void EndUtterance(List<TinyAsrUpdate> updates, bool carrySilence)
    {
        if (_active)
        {
            _onStage?.Invoke("asr-finalize");
            Emit(updates, _recognizer.Finish());
        }
        _active = false;
        _hadSpeech = false;
        _segmentSamples = 0;
        _nextDetection = FirstProbe;
        _earlyLanguage = null;
        _sinceVad = 0;
        _pending.Clear();
        // Never replay already decoded speech at a forced/end-of-turn boundary.
        if (carrySilence) KeepPreRoll();
        else _vadWindow.Clear();
    }

    private void KeepPreRoll()
    {
        if (_vadWindow.Count > PreRoll) _vadWindow.RemoveRange(0, _vadWindow.Count - PreRoll);
        _pending.Clear();
        _pending.AddRange(_vadWindow);
    }

    private void Emit(List<TinyAsrUpdate> updates, IEnumerable<TinyAsrUpdate> ready)
    {
        foreach (var update in ready)
        {
            var absolute = update.Words == null ? update : update with
            {
                Words = update.Words.Select(w => w with
                {
                    StartSeconds = w.StartSeconds + _utteranceOffset,
                    EndSeconds = w.EndSeconds + _utteranceOffset
                }).ToArray()
            };
            updates.Add(absolute);
            // Deliver partial text immediately, including while replaying the identification buffer.
            // Waiting until the entire replay finishes adds avoidable latency without improving accuracy.
            _onUpdate?.Invoke(absolute);
        }
    }

    public IReadOnlyList<TinyAsrUpdate> Finish()
    {
        if (_finished) return Array.Empty<TinyAsrUpdate>();
        var updates = new List<TinyAsrUpdate>();
        if (!_active) BeginUtterance(updates, force: true); // Also handle a short final phrase with no trailing pause.
        EndUtterance(updates, carrySilence: false);
        _finished = true;
        return updates;
    }

    public void Dispose()
    {
        _recognizer.Dispose();
        _detector.Dispose();
        _finished = true;
    }
}
