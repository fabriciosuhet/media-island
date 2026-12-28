using System.IO;
using System.Text.Json;
using MediaIsland.Models;

namespace MediaIsland.Services;

public static class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MediaIsland");

    private static string SettingsFilePath => Path.Combine(SettingsDirectory, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.Hotkeys ??= new HotkeySettings();
                    loaded.RestOpacity = Math.Clamp(loaded.RestOpacity, 0.35, 1.0);
                    loaded.StartWithWindows = StartupService.IsEnabled();
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults on corrupted config
        }

        return new AppSettings
        {
            StartWithWindows = StartupService.IsEnabled()
        };
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(SettingsFilePath, json);
        }
        catch
        {
            // Ignore write errors gracefully
        }
    }
}
