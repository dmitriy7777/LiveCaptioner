namespace LiveCaptioner.Services.Speech;

public sealed record SpeakerTurn(double StartSeconds, int SpeakerId, double? ReplaceFromSeconds = null);
public sealed record SpeakerDetectionOptions(double MatchThreshold = 0.40);

/// <summary>Session-local anonymous clusters. A change needs two consistent voice windows.</summary>
public sealed class SpeakerClustering
{
    private readonly List<float[]> _centroids = [];
    private readonly double _threshold;
    private int _current;
    private int _candidate = -1;
    private float[]? _candidateVector;
    private double _candidateAt;
    private double? _uncertainSince;
    public int SpeakerCount => _centroids.Count;
    public int CurrentSpeakerId => _current;
    public double Similarity(float[] embedding, int speakerId) => speakerId > 0 && speakerId <= _centroids.Count
        ? Cosine(embedding, _centroids[speakerId - 1]) : -1;

    public SpeakerClustering(double threshold)
    {
        if (!double.IsFinite(threshold) || threshold is < 0.20 or > 0.80)
            throw new ArgumentOutOfRangeException(nameof(threshold));
        _threshold = threshold;
    }

    public SpeakerTurn? Observe(float[] embedding, double windowStart)
    {
        var vector = Normalize(embedding);
        if (_centroids.Count == 0)
        {
            _centroids.Add(vector);
            _current = 1;
            return new(windowStart, 1);
        }
        var scores = _centroids.Select(x => Cosine(x, vector)).ToArray();
        var best = Array.IndexOf(scores, scores.Max());
        var currentScore = _current > 0 ? scores[_current - 1] : -1;
        var target = scores[best] >= _threshold ? best + 1 : 0;
        if (target == _current || (currentScore >= _threshold - 0.08 && scores[best] < currentScore + 0.08))
        {
            if (currentScore >= _threshold + 0.05)
                _centroids[_current - 1] = Blend(_centroids[_current - 1], vector, 0.05f);
            var restored = _uncertainSince.HasValue ? new SpeakerTurn(_uncertainSince.Value, _current) : null;
            ClearCandidate();
            return restored;
        }
        if (_candidate == target && _candidateVector != null && Cosine(_candidateVector, vector) >= _threshold)
        {
            if (target == 0 && _centroids.Count < 8)
            {
                _centroids.Add(Blend(_candidateVector, vector, 0.5f));
                target = _centroids.Count;
            }
            var turn = new SpeakerTurn(_candidateAt, target, _uncertainSince);
            _current = target;
            ClearCandidate();
            return turn;
        }
        // Do not confidently label unconfirmed voice changes as the previous person.
        _candidate = target;
        _candidateVector = vector;
        _candidateAt = windowStart;
        _uncertainSince ??= windowStart;
        return new(_uncertainSince.Value, 0);
    }

    private void ClearCandidate() { _candidate = -1; _candidateVector = null; _uncertainSince = null; }
    private static float[] Blend(float[] a, float[] b, float weight) =>
        Normalize(a.Select((x, i) => x * (1 - weight) + b[i] * weight).ToArray());

    public static double Cosine(float[] a, float[] b)
    {
        if (a.Length == 0 || a.Length != b.Length) throw new ArgumentException("Embedding dimensions differ.");
        double dot = 0, aa = 0, bb = 0;
        for (var i = 0; i < a.Length; i++) { dot += a[i] * b[i]; aa += a[i] * a[i]; bb += b[i] * b[i]; }
        return aa > 0 && bb > 0 ? dot / Math.Sqrt(aa * bb) : 0;
    }

    private static float[] Normalize(float[] vector)
    {
        var length = Math.Sqrt(vector.Sum(x => (double)x * x));
        if (length <= 0 || !double.IsFinite(length)) throw new ArgumentException("Invalid voice embedding.");
        return vector.Select(x => (float)(x / length)).ToArray();
    }
}
