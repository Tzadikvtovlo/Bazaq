using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Bazaq.Models;

public enum ThemePreference
{
    System,
    Light,
    Dark
}

public enum ResultsViewMode
{
    List,
    Grid
}

public sealed class ExcludedFolderRule
{
    public string Path { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
}

public sealed class AppSettings
{
    public bool SearchAsYouType { get; set; } = true;
    public bool ClearResultsWhenEmpty { get; set; } = true;
    public bool IncludeSubdirectories { get; set; } = true;
    public bool IgnoreHiddenItems { get; set; } = false;
    public bool IgnoreShortcuts { get; set; } = false;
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
    public List<ExcludedFolderRule> ExcludedFolderRules { get; set; } = new();
    public bool PauseAllExcludedFolders { get; set; } = false;
    public bool CompactFilters { get; set; } = false;
    public ResultsViewMode ViewMode { get; set; } = ResultsViewMode.List;
    public double WindowWidth { get; set; } = 1120;
    public double WindowHeight { get; set; } = 720;

    public string[] GetActiveExcludedFolders()
    {
        if (PauseAllExcludedFolders)
            return Array.Empty<string>();

        if (ExcludedFolderRules.Count == 0 && ExcludedFolders.Count > 0)
        {
            return ExcludedFolders
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim().TrimEnd('\\'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        return ExcludedFolderRules
            .Where(r => r.IsEnabled && !string.IsNullOrWhiteSpace(r.Path))
            .Select(r => r.Path.Trim().TrimEnd('\\'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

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
                {
                    if (loaded.ExcludedFolderRules.Count == 0 && loaded.ExcludedFolders.Count > 0)
                    {
                        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (string raw in loaded.ExcludedFolders)
                        {
                            string norm = (raw ?? string.Empty).Trim().TrimEnd('\\');
                            if (!string.IsNullOrEmpty(norm) && seen.Add(norm))
                                loaded.ExcludedFolderRules.Add(new ExcludedFolderRule { Path = norm, IsEnabled = true });
                        }
                    }
                    return loaded;
                }
            }
        }
        catch { }

        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            ExcludedFolders = ExcludedFolderRules
                .Where(r => !string.IsNullOrWhiteSpace(r.Path))
                .Select(r => r.Path.Trim().TrimEnd('\\'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            Directory.CreateDirectory(SettingsDirectory);
            string json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(SettingsFilePath, json);
        }
        catch { }
    }
}
