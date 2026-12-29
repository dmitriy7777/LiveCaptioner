using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LiveCaptioner;
using LiveCaptioner.Services.Settings;
using LiveCaptioner.Services.Speech;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "LiveCaptioner.csproj"))) root = root.Parent;
        var folder = Path.Combine(root!.FullName, "Tests", "Artifacts", "settings", Guid.NewGuid().ToString("N"));
        var store = new UserSettingsStore(Path.Combine(folder, "settings.json"));
        try
        {
            var first = CreateWindow(store);
            Equal("tinyasr-local", Choice(first, "EngineComboBox"), "first launch engine");
            Equal("auto", Choice(first, "LanguageComboBox"), "first launch language");
            Equal("fast", Choice(first, "TinyAsrModeComboBox"), "first launch TinyASR mode");
            Equal("2", Choice(first, "TinyAsrThreadsComboBox"), "first launch CPU threads");
            Equal(true, Control<CheckBox>(first, "TinyAsrSpeakerSplitCheckBox").IsChecked, "speaker labels enabled by default");
            Control<CheckBox>(first, "TinyAsrSpeakerSplitCheckBox").IsChecked = false;
            Control<Slider>(first, "TinyAsrSpeakerThresholdSlider").Value = 0.52;
            SetChoice(first, "LanguageComboBox", "uk");
            SetChoice(first, "TinyAsrModeComboBox", "balanced");
            SetChoice(first, "TinyAsrThreadsComboBox", "4");
            SetChoice(first, "AudioSourceComboBox", "microphone");
            Control<Slider>(first, "VoskSystemAudioGainSlider").Value = 2.25;
            Control<CheckBox>(first, "VoskSpeakerVectorsCheckBox").IsChecked = false;
            Control<CheckBox>(first, "AlwaysOnTopCheckBox").IsChecked = true;
            Control<Expander>(first, "VoskAdvancedExpander").IsExpanded = true;
            Pump(TimeSpan.FromMilliseconds(750));
            Equal("uk", store.Load()!.Selections["LanguageComboBox"], "automatic save before closing");
            first.Close();

            var second = CreateWindow(store);
            Equal("podcast", Choice(second, "ProfileComboBox"), "saved profile");
            Equal("tinyasr-local", Choice(second, "EngineComboBox"), "restored engine");
            Equal("uk", Choice(second, "LanguageComboBox"), "restored Ukrainian");
            Equal("balanced", Choice(second, "TinyAsrModeComboBox"), "restored balanced mode");
            Equal("4", Choice(second, "TinyAsrThreadsComboBox"), "restored threads");
            Equal(false, Control<CheckBox>(second, "TinyAsrSpeakerSplitCheckBox").IsChecked, "restored speaker toggle");
            Equal(0.52, Control<Slider>(second, "TinyAsrSpeakerThresholdSlider").Value, "restored voice threshold");
            Equal("microphone", Choice(second, "AudioSourceComboBox"), "profile does not overwrite source");
            Equal(2.25, Control<Slider>(second, "VoskSystemAudioGainSlider").Value, "restored gain");
            Equal(false, Control<CheckBox>(second, "VoskSpeakerVectorsCheckBox").IsChecked, "restored checkbox");
            Equal(true, second.Topmost, "restored always on top");
            Equal(true, Control<Expander>(second, "VoskAdvancedExpander").IsExpanded, "restored advanced panel");
            SetChoice(second, "ProfileComboBox", "meeting");
            SetChoice(second, "EngineComboBox", "whisper-balanced");
            SetChoice(second, "LanguageComboBox", "ru");
            SetChoice(second, "AudioSourceComboBox", "microphone");
            second.Close(); // No dispatcher delay: close must flush pending settings.

            var third = CreateWindow(store);
            Equal("meeting", Choice(third, "ProfileComboBox"), "restored meeting profile");
            Equal("whisper-balanced", Choice(third, "EngineComboBox"), "manual engine survives profile defaults");
            Equal("ru", Choice(third, "LanguageComboBox"), "restored Russian");
            Equal("microphone", Choice(third, "AudioSourceComboBox"), "manual source survives meeting preset");
            SetChoice(third, "ProfileComboBox", "podcast");
            Equal("tinyasr-local", Choice(third, "EngineComboBox"), "podcast preset now uses TinyASR");
            Equal("ru", Choice(third, "LanguageComboBox"), "preset preserves selected language");
            SetChoice(third, "LanguageComboBox", "auto");
            third.Close();
            var automatic = CreateWindow(store);
            Equal("auto", Choice(automatic, "LanguageComboBox"), "automatic mode survives restart");
            automatic.Close();

            File.WriteAllText(store.FilePath, "{ invalid json");
            var corrupt = CreateWindow(store);
            Equal("tinyasr-local", Choice(corrupt, "EngineComboBox"), "invalid JSON fallback");
            corrupt.Close();
            File.WriteAllText(store.FilePath, new string(' ', 256 * 1024 + 1));
            var oversized = CreateWindow(store);
            Equal("tinyasr-local", Choice(oversized, "EngineComboBox"), "oversized preferences fallback");
            oversized.Close();
            store.Save(new UserPreferences
            {
                Selections = new() { ["EngineComboBox"] = "removed-engine", ["LanguageComboBox"] = "unknown" },
                Values = new() { ["VoskSystemAudioGainSlider"] = 999 }
            });
            var unknown = CreateWindow(store);
            Equal("tinyasr-local", Choice(unknown, "EngineComboBox"), "unknown engine fallback");
            Equal("auto", Choice(unknown, "LanguageComboBox"), "unknown language fallback");
            Equal(4d, Control<Slider>(unknown, "VoskSystemAudioGainSlider").Value, "slider value is constrained");
            unknown.Close();
            File.WriteAllText(store.FilePath, "{\"Selections\":null,\"Toggles\":null,\"Values\":null}");
            var nulls = CreateWindow(store);
            Equal("tinyasr-local", Choice(nulls, "EngineComboBox"), "null dictionaries fallback");
            nulls.Close();

            var previous = File.ReadAllText(store.FilePath);
            try
            {
                store.Save(new UserPreferences { Values = new() { ["invalid"] = double.NaN } });
                throw new Exception("Invalid JSON number was accepted.");
            }
            catch (ArgumentException) { }
            Equal(previous, File.ReadAllText(store.FilePath), "failed save preserves previous file");
            Equal(0, Directory.GetFiles(folder, "*.tmp").Length, "temporary files cleaned up");
            VerifySpeakerCaptions(store);
            Console.WriteLine("All settings checks passed. Production user settings were not touched.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally { application.Shutdown(); }
    }

    private static MainWindow CreateWindow(UserSettingsStore store) =>
        (MainWindow)Activator.CreateInstance(typeof(MainWindow), BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, args: [store], culture: null)!;

    private static void VerifySpeakerCaptions(UserSettingsStore store)
    {
        var window = CreateWindow(store);
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        using var service = new TinyAsrRecognitionService();
        typeof(MainWindow).GetField("_tinyAsrRecognition", flags)!.SetValue(window, service);
        typeof(MainWindow).GetField("_tinySpeakerSplitEnabled", flags)!.SetValue(window, true);
        object? Call(string name, params object?[] arguments) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, arguments);
        Call("OnTinyAsrTextReceived", service, new TinyAsrUpdate("commit", "First second", Words:
            [new("First", 0.2, 0.8), new("second", 3.2, 3.8)]));
        Call("OnTinyAsrSpeakerTurn", service, new SpeakerTurn(0, 1));
        Call("OnTinyAsrSpeakerTurn", service, new SpeakerTurn(3, 2));
        Pump(TimeSpan.FromMilliseconds(80));
        var exported = (string)Call("BuildTranscriptText")!;
        Equal(true, exported.Contains("Speaker 1") && exported.Contains("Speaker 2"), "WPF speaker headers exported");
        Equal(true, exported.Contains("00:00:00.20") && exported.Contains("00:00:03.80"), "audio timestamps exported");
        Equal(2, Control<StackPanel>(window, "CaptionPanel").Children.Count, "WPF separate speaker rows");
        Call("OnTinyAsrTextReceived", service, new TinyAsrUpdate("commit", "long turn", Words:
            [new("long", 25, 25.8), new("turn", 45, 45.8)]));
        Pump(TimeSpan.FromMilliseconds(80));
        Equal(2, Control<StackPanel>(window, "CaptionPanel").Children.Count, "continuing speaker keeps one WPF row across pauses and 20 seconds");
        Call("ClearButton_Click", null, new RoutedEventArgs());
        Call("OnTinyAsrTextReceived", service, new TinyAsrUpdate("partial", "second third", Words:
            [new("second", 45, 45.8), new("third", 46, 46.4)]));
        Pump(TimeSpan.FromMilliseconds(80));
        exported = (string)Call("BuildTranscriptText")!;
        Equal(true, exported.Contains("Speaker 2") && exported.Contains("third") && !exported.Contains("second"),
            "WPF clear keeps identity and excludes old partial words");
        window.Close();
    }
    private static T Control<T>(MainWindow window, string name) where T : class => (T)window.FindName(name);
    private static string Choice(MainWindow window, string name)
    {
        var item = (ComboBoxItem)Control<ComboBox>(window, name).SelectedItem;
        return (item.Tag ?? item.Content).ToString()!;
    }
    private static void SetChoice(MainWindow window, string name, string key)
    {
        var combo = Control<ComboBox>(window, name);
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().Single(x => (x.Tag ?? x.Content).ToString() == key);
    }
    private static void Equal<T>(T expected, T actual, string label)
    {
        if (!Equals(expected, actual)) throw new Exception($"{label}: expected {expected}, actual {actual}");
        Console.WriteLine("PASS: " + label);
    }
    private static void Pump(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = duration };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
