using System.Text.Json;
using System.Text.Json.Serialization;
using DropShift.Core.Models;

namespace DropShift.Core.Services;

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static UserPreferences Load()
    {
        try
        {
            if (!File.Exists(AppPaths.SettingsFile)) return new UserPreferences();
            var json = File.ReadAllText(AppPaths.SettingsFile);
            return JsonSerializer.Deserialize<UserPreferences>(json, Json) ?? new UserPreferences();
        }
        catch (Exception ex)
        {
            Log.Error("settings.json unreadable, using defaults", ex);
            return new UserPreferences();
        }
    }

    public static void Save(UserPreferences prefs)
    {
        Directory.CreateDirectory(AppPaths.SettingsDir);
        var tmp = AppPaths.SettingsFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(prefs, Json));
        File.Move(tmp, AppPaths.SettingsFile, overwrite: true);
    }

    public static void EnsureExists()
    {
        if (!File.Exists(AppPaths.SettingsFile)) Save(new UserPreferences());
    }
}
