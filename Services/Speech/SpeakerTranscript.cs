using System.Text;

namespace LiveCaptioner.Services.Speech;

public sealed record SpeakerCaption(double StartSeconds, double EndSeconds, int SpeakerId, string Text, bool IsPartial);

/// <summary>Align anonymous voice turns to ASR word times, including late speaker corrections.</summary>
public sealed class SpeakerTranscript
{
    private readonly List<TinyAsrWord> _committed = [];
    private IReadOnlyList<TinyAsrWord> _partial = [];
    private readonly List<SpeakerTurn> _turns = [];
    private double _clearBefore = -1;

    public void ClearText()
    {
        _clearBefore = _committed.Concat(_partial).Select(w => w.EndSeconds).DefaultIfEmpty(_clearBefore).Max();
        _committed.Clear(); _partial = [];
    }

    public void Apply(TinyAsrUpdate update)
    {
        if (update.Words == null) return;
        var visible = update.Words.Where(w => w.EndSeconds > _clearBefore).ToArray();
        if (update.Kind == "commit") { _committed.AddRange(visible); _partial = []; }
        else if (update.Kind == "partial") _partial = visible;
    }

    public void Apply(SpeakerTurn turn)
    {
        if (!double.IsFinite(turn.StartSeconds) || turn.StartSeconds < 0 || turn.SpeakerId is < 0 or > 8 ||
            (turn.ReplaceFromSeconds.HasValue && (!double.IsFinite(turn.ReplaceFromSeconds.Value) || turn.ReplaceFromSeconds < 0)))
            throw new ArgumentException("Invalid speaker turn.");
        // Confirmation may revise a provisional unknown turn, never copy caption words.
        var from = Math.Min(turn.StartSeconds, turn.ReplaceFromSeconds ?? turn.StartSeconds);
        var previous = _turns.LastOrDefault(t => t.StartSeconds < from)?.SpeakerId ?? 0;
        _turns.RemoveAll(t => t.StartSeconds >= from);
        if (turn.StartSeconds > from) _turns.Add(new(from, previous));
        _turns.Add(turn);
    }

    public IReadOnlyList<SpeakerCaption> Render()
    {
        var rows = new List<SpeakerCaption>();
        var text = new StringBuilder();
        double start = 0, end = 0;
        var speaker = -1;
        var isPartial = false;
        var turnIndex = -1;
        foreach (var item in _committed.Select(w => (Word: w, Partial: false))
                     .Concat(_partial.Select(w => (Word: w, Partial: true))))
        {
            var w = item.Word;
            if (string.IsNullOrWhiteSpace(w.Text)) continue;
            var midpoint = (w.StartSeconds + w.EndSeconds) / 2;
            while (turnIndex + 1 < _turns.Count && _turns[turnIndex + 1].StartSeconds <= midpoint) turnIndex++;
            var id = turnIndex >= 0 ? _turns[turnIndex].SpeakerId : 0;
            if (text.Length > 0 && id != speaker)
            {
                rows.Add(new(start, end, speaker, text.ToString(), isPartial));
                text.Clear(); isPartial = false;
            }
            if (text.Length == 0) { start = Math.Max(0, w.StartSeconds); speaker = id; }
            else if (!w.Join) text.Append(' ');
            text.Append(w.Text);
            end = Math.Max(start, w.EndSeconds);
            isPartial |= item.Partial;
        }
        if (text.Length > 0) rows.Add(new(start, end, speaker, text.ToString(), isPartial));
        return rows;
    }
}
