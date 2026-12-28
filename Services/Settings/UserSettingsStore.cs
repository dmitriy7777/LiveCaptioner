using System.IO;
using System.Text;
using System.Text.Json;

namespace LiveCaptioner.Services.Settings;

public sealed class UserPreferences
{
    public Dictionary<string, string> Selections { get; set; } = new();
    public Dictionary<string, bool> Toggles { get; set; } = new();
    public Dictionary<string, double> Values { get; set; } = new();
}

/// <summary>Per-user preferences only. Never stores transcripts, credentials or model data.</summary>
public sealed class UserSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public string FilePath { get; }

    public UserSettingsStore(string? filePath = null)
    {
        FilePath = filePath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LiveCaptioner", "settings.json");
    }

    public UserPreferences? Load()
    {
        if (!File.Exists(FilePath)) return null;
        if (new FileInfo(FilePath).Length > 256 * 1024)
            throw new InvalidDataException("The preferences file is too large.");
        var settings = JsonSerializer.Deserialize<UserPreferences>(File.ReadAllText(FilePath));
        if (settings != null)
        {
            settings.Selections ??= new();
            settings.Toggles ??= new();
            settings.Values ??= new();
        }
        return settings;
    }

    public void Save(UserPreferences settings)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(FilePath))!;
        Directory.CreateDirectory(directory);
        // Rename a complete file in the same directory; a failed write leaves the previous preferences intact.
        var temporary = Path.Combine(directory, $"settings-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, JsonOptions), new UTF8Encoding(false));
            File.Move(temporary, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
