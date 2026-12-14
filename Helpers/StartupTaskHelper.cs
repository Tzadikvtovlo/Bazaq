using System;
using System.Diagnostics;
using Microsoft.Win32;

namespace Bazaq.Helpers;

public static class StartupTaskHelper
{
    private const string TaskName = "BazaqAutoStart";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "Bazaq";

    public static bool SetStartup(bool enabled, bool isAdmin)
    {
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exePath)) return false;

        try
        {
            if (isAdmin)
            {
                // Clean any Run registry entry first
                RemoveRunKey();

                if (enabled)
                {
                    var psi = new ProcessStartInfo("schtasks.exe",
                        $"/Create /TN \"{TaskName}\" /TR \"\\\"{exePath}\\\" --minimized\" /SC ONLOGON /RL HIGHEST /F")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };
                    using var p = Process.Start(psi);
                    p?.WaitForExit(4000);
                    return p?.ExitCode == 0;
                }
                else
                {
                    var psi = new ProcessStartInfo("schtasks.exe", $"/Delete /TN \"{TaskName}\" /F")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };
                    using var p = Process.Start(psi);
                    p?.WaitForExit(4000);
                    return true;
                }
            }
            else
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
                if (key is null) return false;

                if (enabled)
                    key.SetValue(AppValueName, $"\"{exePath}\" --minimized");
                else
                    key.DeleteValue(AppValueName, throwOnMissingValue: false);

                return true;
            }
        }
        catch
        {
            return false;
        }
    }

    private static void RemoveRunKey()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            key?.DeleteValue(AppValueName, throwOnMissingValue: false);
        }
        catch { }
    }
}
