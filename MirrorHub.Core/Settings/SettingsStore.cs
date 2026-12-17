using System.Text.Json;
using MirrorHub.Core.Configuration;

namespace MirrorHub.Core.Settings;

/// <summary>
/// Loads / saves <see cref="MirrorHubSettings"/> to
/// <c>%APPDATA%\MirrorHubDesktop\settings.json</c>. Missing or invalid files fall back to defaults.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions _json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public string FilePath { get; }

    public SettingsStore()
    {
        FilePath = Path.Combine(AppEnvironment.RoamingStateDir, "settings.json");
    }

    /// <summary>
    /// A store backed by a specific file.
    /// </summary>
    /// <remarks>
    /// For tests. Without it anything that takes a <see cref="SettingsStore"/>
    /// reads — and on save, overwrites — the settings of whoever is running the
    /// suite, which makes the result depend on the developer's own preferences
    /// and quietly edits them.
    /// </remarks>
    public SettingsStore(string filePath)
    {
        FilePath = filePath;
    }

    public MirrorHubSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new MirrorHubSettings();
            var text = File.ReadAllText(FilePath);
            if (string.IsNullOrWhiteSpace(text)) return new MirrorHubSettings();
            return JsonSerializer.Deserialize<MirrorHubSettings>(text, _json)
                   ?? new MirrorHubSettings();
        }
        catch
        {
            return new MirrorHubSettings();
        }
    }

    public void Save(MirrorHubSettings settings)
    {
        var text = JsonSerializer.Serialize(settings, _json);
        if (Path.GetDirectoryName(FilePath) is { Length: > 0 } directory)
            Directory.CreateDirectory(directory);
        File.WriteAllText(FilePath, text);
    }
}