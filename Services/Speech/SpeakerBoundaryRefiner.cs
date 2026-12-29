namespace LiveCaptioner.Services.Speech;

/// <summary>Compare both sides of a confirmed voice change using recent audio, never ASR text.</summary>
public static class SpeakerBoundaryRefiner
{
    public static double Refine(double coarse, double historyStart, float[] history,
        Func<float[], float[]> speechOnly, Func<float[], float[]> embedding,
        Func<float[], int, double> similarity, int previousSpeaker, int nextSpeaker)
    {
        const int rate = 16000;
        const double context = 1.6;
        var best = coarse;
        var bestScore = double.NegativeInfinity;
        // Five locations, only when the voice identity has actually changed. No ongoing delay buffer.
        foreach (var offset in new[] { -1d, -0.5, 0, 0.5, 1 })
        {
            var at = coarse + offset;
            var leftStart = (int)Math.Round((at - context - historyStart) * rate);
            var split = (int)Math.Round((at - historyStart) * rate);
            var rightEnd = (int)Math.Round((at + context - historyStart) * rate);
            if (leftStart < 0 || rightEnd > history.Length || split <= leftStart) continue;
            var left = speechOnly(history.AsSpan(leftStart, split - leftStart).ToArray());
            var right = speechOnly(history.AsSpan(split, rightEnd - split).ToArray());
            if (left.Length < rate * 3 / 5 || right.Length < rate * 3 / 5) continue;
            var a = embedding(left);
            var b = embedding(right);
            var oldLeft = similarity(a, previousSpeaker);
            var newRight = similarity(b, nextSpeaker);
            var oldMargin = oldLeft - similarity(a, nextSpeaker);
            var newMargin = newRight - similarity(b, previousSpeaker);
            // Both sides must independently support the requested direction of the change.
            if (oldLeft < 0.25 || newRight < 0.25 || oldMargin < 0.08 || newMargin < 0.08) continue;
            var score = oldMargin + newMargin;
            if (score > bestScore + 0.02 || (Math.Abs(score - bestScore) <= 0.02 && Math.Abs(offset) < Math.Abs(best - coarse)))
            {
                bestScore = score;
                best = at;
            }
        }
        return best;
    }
}
