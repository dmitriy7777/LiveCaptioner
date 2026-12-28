# Default engine and saved preferences

First-launch defaults are TinyASR, automatic EN/RU/UK detection (`auto`), Fast mode, two CPU threads and Windows system audio. After a user selects a different language, engine or recognition setting, the next launch restores that choice. All existing engines remain available. Existing saved explicit language choices are preserved on upgrade; selecting `auto` once enables automatic switching thereafter.

Preferences are stored separately for each Windows user:

```text
%LOCALAPPDATA%\LiveCaptioner\settings.json
```

Changes save automatically after a 500 ms debounce; normal window close also immediately flushes the current values. The file contains stable selection keys rather than ComboBox indexes. It is written through a temporary file in the same directory and renamed when complete. It stays outside the project and is not committed or copied into published builds.

Saved controls:

- Language, engine, source and profile.
- TinyASR Fast/Balanced mode and CPU thread count.
- Whisper model and audio chunk duration.
- Vosk partial text, vocabulary, gain, noise gate, paragraph/speaker/formatting options, thresholds and advanced panel expansion.
- OpenAI language mode, realtime preset, local speaker split, language filtering and chunk duration.
- Always on top.

Credentials and transcript text are never included. Model files, runtime binaries, window position and current recording state are not stored. Launching the app never starts recording automatically.

Profile handling is deliberate: restore the saved profile, apply its defaults, then restore all saved manual overrides. Thus a user can keep the Meeting profile while explicitly selecting another engine or microphone. Selecting a profile in the UI still applies the corresponding preset; Podcast/Video now selects TinyASR and preserves the current language. TinyASR accepts `auto`, `en`, `ru` and `uk`. A detected language updates only the indicator, so it does not replace the saved `auto` selection with a manual language.

Missing preferences use defaults. Unknown choices are ignored and numeric values are constrained to their control ranges. Invalid, oversized or unreadable JSON generates a log warning and uses defaults. A write failure is logged and does not terminate the app; while stopped it also displays a short status message. A failed write does not intentionally delete the previous valid file.

## Verification — 2026-12-28

Debug and Release builds passed with 0 warnings and 0 errors. The integration test constructs real WPF windows using a separate settings store under ignored `Tests/Artifacts`; it does not change the Windows user's live preferences:

```powershell
dotnet run --project Tests\SettingsSmoke\SettingsSmoke.csproj -p:RestoreFallbackFolders=
```

Passed: first-launch defaults; autosave before closing; restored Ukrainian, Balanced, four threads, microphone, gain, checkbox, Always on top and expansion; saved settings winning over profile defaults; Russian with a different engine; immediate close saving without waiting for debounce; Podcast choosing TinyASR without resetting language; malformed/null/oversized JSON; unknown selections; clamped values; failed serialization preserving the old file and cleaning temporary files.

The initial preferences update was tested through the normal Release UI by restoring Ukrainian and Balanced. The subsequent automatic-language update also checks persisted `auto` in the test suite. Auto/Fast/two threads is now enabled on the source computer after a successful mixed-language system-audio test. Speech recognition measurements are in [manual TinyASR validation](TinyASR-validation.md) and [automatic language detection](TinyASR-auto-language.md).
