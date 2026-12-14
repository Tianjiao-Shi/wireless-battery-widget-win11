using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WirelessBatteryWidget.Services;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DockMode
{
    SecondaryTaskbar,
    PrimaryTaskbar,
    PrimaryBottomRight
}

public sealed class AppSettings
{
    public DockMode DockMode { get; set; } = DockMode.SecondaryTaskbar;

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WirelessBatteryWidget",
        "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return new AppSettings();
            var json = File.ReadAllText(SettingsPath);
            return JsonSerializer.Deserialize<AppSettings>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            }) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsPath, json);
        }
        catch
        {
            // Ignore settings write errors so UI never crashes on read-only profiles.
        }
    }
}
