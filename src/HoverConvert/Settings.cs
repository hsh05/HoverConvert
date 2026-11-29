using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace HoverConvert;

/// <summary>Persistent settings (%LOCALAPPDATA%\HoverConvert\settings.json) and the "start with Windows" switch.</summary>
public sealed class Settings
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "HoverConvert";
    private static readonly string FilePath = Path.Combine(Log.Directory, "settings.json");

    public bool WelcomeShown { get; set; }

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch (Exception ex) { Log.Error("Reading settings failed", ex); }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Log.Directory);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log.Error("Saving settings failed", ex); }
    }

    public static bool StartWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunValue) is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue(RunValue, $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue(RunValue, throwOnMissingValue: false);
        }
    }

    /// <summary>Keeps the autostart entry pointing at this exe if the app was moved or updated.</summary>
    public static void RefreshStartupPath()
    {
        try { if (StartWithWindows) StartWithWindows = true; } catch { }
    }
}
