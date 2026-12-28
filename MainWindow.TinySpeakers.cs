using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LiveCaptioner.Services.Speech;

namespace LiveCaptioner;

public partial class MainWindow
{
    private bool _tinySpeakerSplitEnabled;
    private SpeakerTranscript _tinySpeakerTranscript = new();
    private readonly List<(Border Container, TextBlock Header, TextBlock Text)> _tinySpeakerRows = [];
    private static readonly Color[] SpeakerColors =
    [
        Color.FromRgb(124, 212, 255), Color.FromRgb(255, 196, 124), Color.FromRgb(151, 226, 157),
        Color.FromRgb(214, 173, 255), Color.FromRgb(255, 156, 184), Color.FromRgb(111, 226, 213),
        Color.FromRgb(239, 226, 124), Color.FromRgb(177, 192, 255)
    ];

    private void OnTinyAsrSpeakerTurn(object? sender, SpeakerTurn turn) => Dispatcher.BeginInvoke(() =>
    {
        if (!ReferenceEquals(sender, _tinyAsrRecognition)) return;
        _tinySpeakerTranscript.Apply(turn);
        RenderTinySpeakerCaptions();
    });

    private void OnTinyAsrSpeakerStatus(object? sender, string message) => Dispatcher.BeginInvoke(() =>
    {
        if (ReferenceEquals(sender, _tinyAsrRecognition)) TinyAsrSpeakerStatusText.Text = message;
    });

    private void RenderTinySpeakerCaptions()
    {
        var captions = _tinySpeakerTranscript.Render();
        while (_tinySpeakerRows.Count > captions.Count)
        {
            CaptionPanel.Children.Remove(_tinySpeakerRows[^1].Container);
            _tinySpeakerRows.RemoveAt(_tinySpeakerRows.Count - 1);
        }
        for (var i = 0; i < captions.Count; i++)
        {
            var caption = captions[i];
            if (i >= _tinySpeakerRows.Count)
            {
                var text = CreateCaptionParagraph("", "");
                var stack = (StackPanel)text.Parent;
                _tinySpeakerRows.Add(((Border)stack.Parent, (TextBlock)stack.Children[0], text));
            }
            var row = _tinySpeakerRows[i];
            var name = caption.SpeakerId == 0 ? "Speaker ?" : $"Speaker {caption.SpeakerId}";
            var header = $"{AudioTime(caption.StartSeconds)} – {AudioTime(caption.EndSeconds)}  {name}";
            if (row.Header.Text != header) row.Header.Text = header;
            var color = caption.SpeakerId == 0 ? Colors.LightGray : SpeakerColors[(caption.SpeakerId - 1) % SpeakerColors.Length];
            if (row.Header.Foreground is not SolidColorBrush brush || brush.Color != color)
                row.Header.Foreground = new SolidColorBrush(color);
            if (row.Text.Text != caption.Text) row.Text.Text = caption.Text;
            row.Text.Opacity = caption.IsPartial ? 0.82 : 1;
        }
        if (captions.Count > 0)
        {
            _lastCaptionText = captions[^1].Text;
            CaptionScrollViewer.ScrollToEnd();
            StatusText.Text = "TinyASR: local captions with speaker labels.";
        }
    }

    private static string AudioTime(double seconds) => TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(@"hh\:mm\:ss\.ff");
}
