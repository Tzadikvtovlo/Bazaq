using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Bazaq.Models;

public enum ThemePreference
{
    System,
    Light,
    Dark
}

public sealed class AppSettings
{
    public bool SearchAsYouType { get; set; } = true;
    public bool ClearResultsWhenEmpty { get; set; } = true;
    public bool IncludeSubdirectories { get; set; } = true;
    public bool IgnoreHiddenItems { get; set; } = false;
    public bool CalculateFolderSizes { get; set; } = false;
    public bool AutoIndexRemovableDrives { get; set; } = false;
    public bool WatchFixedNtfsDrives { get; set; } = true;
    public bool EnableIndexCache { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    public bool StartMinimizedOnStartup { get; set; } = true;
    public bool StartAsAdministratorOnStartup { get; set; } = false;
    public bool ShowTrayIcon { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public bool CloseToTray { get; set; } = true;

    public uint HotKeyModifiers { get; set; } = 0x0002;
    public uint HotKeyVirtualKey { get; set; } = 0xC0;
    public bool EnableGlobalHotKey { get; set; } = true;

    public ThemePreference Theme { get; set; } = ThemePreference.System;
    public int MaxResultsDisplay { get; set; } = 100_000;
    public List<char> ExcludedFixedDrives { get; set; } = new();
    public List<string> ExcludedFolders { get; set; } = new();

    public bool CompactFilters { get; set; } = false;
    public double WindowWidth { get; set; } = 1120;
    public double WindowHeight { get; set; } = 720;

    private static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Bazaq");

    private static string SettingsFilePath => Path.Combine(SettingsDirectory, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                string json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                    return loaded;
            }
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            string json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(SettingsFilePath, json);
        }
        catch { }
    }
}

