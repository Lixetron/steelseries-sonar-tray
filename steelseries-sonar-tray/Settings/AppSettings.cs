using System.IO;
using System.Text.Json;

namespace SonarQuickMixer.Settings;

public sealed class AppSettings
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Lixetron",
        "SonarQuickMixer",
        "settings.json");

    public bool RunAtWindowsStartup { get; set; }
    public bool MediaKeysOverride { get; set; }
    public string MediaKeysOverrideChannel { get; set; } = "master";
    public bool VolumeOverlayEnabled { get; set; } = true;
    public bool DiscordScreenshareEchoFix { get; set; }
    public bool AudioVisualizerEnabled { get; set; } = true;
    public TrayIconStyle TrayIconStyle { get; set; } = TrayIconStyle.Auto;
    /// <summary>"auto" (follow Windows) or a language code such as "en" / "ru".</summary>
    public string Language { get; set; } = "auto";
    public bool MidiEnabled { get; set; }
    public float MidiRelativeStep { get; set; } = 0.02f;
    public bool ShowDeviceName { get; set; } = true;
    public bool ShowDeviceBattery { get; set; } = true;
    public bool ShowDeviceConnection { get; set; } = true;
    public bool ShowMidiDeviceName { get; set; } = true;
    public bool ShowOutputDeviceSelector { get; set; } = true;
    public bool ShowMicrophoneDeviceSelector { get; set; } = true;

    private static readonly object Sync = new();

    public static AppSettings Load()
    {
        try
        {
            lock (Sync)
            {
                if (!File.Exists(SettingsPath))
                {
                    return new AppSettings();
                }

                var json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            }
        }
        catch
        {
            JsonFileStore.PreserveCorrupt(SettingsPath);
            return new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            lock (Sync)
            {
                var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
                JsonFileStore.TryWriteAllText(SettingsPath, json);
            }
        }
        catch
        {
            // Settings persistence is best-effort for the MVP.
        }
    }
}
