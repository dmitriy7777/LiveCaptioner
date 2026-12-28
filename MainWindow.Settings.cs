using System.IO;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Threading;
using LiveCaptioner.Services.Diagnostics;
using LiveCaptioner.Services.Settings;

namespace LiveCaptioner;

public partial class MainWindow
{
    private readonly UserSettingsStore _settingsStore;
    private bool _isRestoringSettings = true;
    private DispatcherTimer? _settingsSaveTimer;

    // Explicit lists ensure that captions, credentials and status text can never enter the preferences file.
    private ComboBox[] PreferenceChoices =>
    [
        ProfileComboBox, AudioSourceComboBox, LanguageComboBox, EngineComboBox, ModelComboBox,
        TinyAsrModeComboBox, TinyAsrThreadsComboBox, OpenAILanguageModeComboBox, OpenAIRealtimePresetComboBox
    ];

    private CheckBox[] PreferenceToggles =>
    [
        AlwaysOnTopCheckBox, VoskPartialResultsCheckBox, VoskInterviewVocabularyCheckBox,
        VoskSystemNoiseGateCheckBox, VoskAutoSpeakerTurnsCheckBox, VoskSpeakerVectorsCheckBox,
        VoskSentenceFormattingCheckBox, OpenAIRealtimeSpeakerSplitCheckBox, OpenAIPreserveLanguageCheckBox,
        TinyAsrSpeakerSplitCheckBox
    ];

    private Slider[] PreferenceValues =>
    [
        ChunkSecondsSlider, OpenAIChunkSecondsSlider, VoskSystemAudioGainSlider,
        VoskSpeakerVectorThresholdSlider, VoskSpeakerPauseSlider, TinyAsrSpeakerThresholdSlider
    ];

    private void InitializePreferences()
    {
        UserPreferences? saved = null;
        try { saved = _settingsStore.Load(); }
        catch (Exception ex) when (IsPreferencesError(ex))
        {
            AppLogger.Warn($"Could not load preferences; using defaults: {ex.Message}");
        }

        // Apply a saved profile's defaults BEFORE restoring its manual overrides, never afterwards.
        if (saved?.Selections.TryGetValue(ProfileComboBox.Name, out var profile) == true)
            RestoreChoice(ProfileComboBox, profile);
        ApplySelectedProfile(updateStatus: false);
        if (saved != null)
        {
            foreach (var choice in PreferenceChoices)
                if (saved.Selections.TryGetValue(choice.Name, out var key)) RestoreChoice(choice, key);
            foreach (var toggle in PreferenceToggles)
                if (saved.Toggles.TryGetValue(toggle.Name, out var value)) toggle.IsChecked = value;
            foreach (var slider in PreferenceValues)
                if (saved.Values.TryGetValue(slider.Name, out var value) && double.IsFinite(value))
                    slider.Value = Math.Clamp(value, slider.Minimum, slider.Maximum);
            if (saved.Toggles.TryGetValue(VoskAdvancedExpander.Name, out var expanded))
                VoskAdvancedExpander.IsExpanded = expanded;
        }
        _activeEngineKey = GetSelectedEngineKey();
        _activeLanguage = GetSelectedLanguage();
        _isRestoringSettings = false;

        _settingsSaveTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _settingsSaveTimer.Tick += (_, _) => SavePreferences();
        foreach (var choice in PreferenceChoices) choice.SelectionChanged += (_, _) => SchedulePreferencesSave();
        foreach (var toggle in PreferenceToggles)
        {
            toggle.Checked += (_, _) => SchedulePreferencesSave();
            toggle.Unchecked += (_, _) => SchedulePreferencesSave();
        }
        foreach (var slider in PreferenceValues) slider.ValueChanged += (_, _) => SchedulePreferencesSave();
        VoskAdvancedExpander.Expanded += (_, _) => SchedulePreferencesSave();
        VoskAdvancedExpander.Collapsed += (_, _) => SchedulePreferencesSave();
    }

    private static string ChoiceKey(ComboBoxItem item) => (item.Tag ?? item.Content)?.ToString() ?? "";

    private static void RestoreChoice(ComboBox choice, string key)
    {
        var item = choice.Items.OfType<ComboBoxItem>().FirstOrDefault(x => ChoiceKey(x) == key);
        if (item != null) choice.SelectedItem = item; // Unknown/removed values retain the applicable default.
    }

    private void SchedulePreferencesSave()
    {
        if (_isRestoringSettings || _isApplyingProfile || _settingsSaveTimer == null) return;
        _settingsSaveTimer.Stop();
        _settingsSaveTimer.Start();
    }

    private void SavePreferences()
    {
        _settingsSaveTimer?.Stop();
        if (_isRestoringSettings || _isApplyingProfile) return;
        var preferences = new UserPreferences
        {
            Selections = PreferenceChoices.Where(x => x.SelectedItem is ComboBoxItem)
                .ToDictionary(x => x.Name, x => ChoiceKey((ComboBoxItem)x.SelectedItem)),
            Toggles = PreferenceToggles.ToDictionary(x => x.Name, x => x.IsChecked == true),
            Values = PreferenceValues.ToDictionary(x => x.Name, x => x.Value)
        };
        preferences.Toggles[VoskAdvancedExpander.Name] = VoskAdvancedExpander.IsExpanded;
        try { _settingsStore.Save(preferences); }
        catch (Exception ex) when (IsPreferencesError(ex))
        {
            AppLogger.Warn($"Could not save preferences: {ex.Message}");
            if (!_isRunning) StatusText.Text = "Could not save settings. Check access to the Windows user settings folder.";
        }
    }

    private static bool IsPreferencesError(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or NotSupportedException;
}
