using System.Text.Json;
using System.Text.Json.Serialization;

namespace Matrishka.Logging;

/// <summary>
/// User-toggleable settings persisted as JSON in the OS application-data folder.
/// Loaded once at startup; written back whenever the user changes something in SettingsView.
/// </summary>
public sealed class AppSettings
{
    [JsonPropertyName("loggingEnabled")]
    public bool LoggingEnabled { get; set; }

    /// <summary>Optional override for the log directory. If null, logs go next to the exe.</summary>
    [JsonPropertyName("logDirectory")]
    public string? LogDirectory { get; set; }

    /// <summary>Argon2id preset for new pack operations: <c>fast</c> / <c>normal</c> / <c>paranoid</c>.</summary>
    [JsonPropertyName("kdfStrength")]
    public string KdfStrength { get; set; } = "normal";

    /// <summary>
    /// Output filename pattern for <c>pack</c>. Supported merge fields:
    /// <c>{xyz}</c> = three random ASCII alphanumerics regenerated until the name is free,
    /// <c>{FileName}</c> = source base name (no extension),
    /// <c>{ext}</c> = source extension including the dot.
    /// </summary>
    [JsonPropertyName("encodedPattern")]
    public string EncodedPattern { get; set; } = "Encoded_{xyz}_{FileName}{ext}";

    /// <summary>
    /// Output filename pattern for <c>extract</c>. Same merge fields as <see cref="EncodedPattern"/>.
    /// </summary>
    [JsonPropertyName("recoveredPattern")]
    public string RecoveredPattern { get; set; } = "recovered_{xyz}_{FileName}{ext}";

    /// <summary>Absolute path to the settings file.</summary>
    public static string SettingsPath { get; } = ComputeSettingsPath();

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>Read settings from disk. Missing or malformed file → fresh defaults (logging off).</summary>
    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            }
        }
        catch
        {
            // Settings corrupted — treat as defaults.
        }
        return new AppSettings();
    }

    /// <summary>Atomically write settings to disk (tmp + rename).</summary>
    public void Save()
    {
        string? dir = Path.GetDirectoryName(SettingsPath);
        if (dir is not null) Directory.CreateDirectory(dir);

        string tmp = SettingsPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Options));
        File.Move(tmp, SettingsPath, overwrite: true);
    }

    private static string ComputeSettingsPath()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "Matrishka", "settings.json");
    }
}
