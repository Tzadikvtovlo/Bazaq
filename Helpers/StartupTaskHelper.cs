using System;
using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;

namespace Bazaq.Helpers;

public readonly record struct StartupResult(bool Success, bool UserCancelled = false, string? ErrorMessage = null);

public static class StartupTaskHelper
{
    private const string TaskName = "BazaqAutoStart";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "Bazaq";

    public static bool IsElevatedStartupTaskPresent()
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/Query /TN \"{TaskName}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var p = Process.Start(psi);
            if (p is null) return false;

            string err = p.StandardError.ReadToEnd();
            p.WaitForExit(4000);
            if (p.ExitCode == 0) return true;

            return err.Contains("Access is denied", StringComparison.OrdinalIgnoreCase) ||
                   err.Contains("הגישה נדחתה", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static StartupResult SetStartup(bool enabled, bool startMinimized, bool startAsAdmin, bool isCurrentlyAdmin)
    {
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exePath))
            return new StartupResult(false, ErrorMessage: "לא ניתן לאתר את נתיב הקובץ של התוכנה.");

        string args = startMinimized ? " --minimized" : string.Empty;

        try
        {
            if (enabled && startAsAdmin)
            {
                RemoveRunKey();
                string tr = startMinimized
                    ? $"\\\"{exePath}\\\" --minimized"
                    : $"\\\"{exePath}\\\"";

                return RunSchtasks(
                    $"/Create /TN \"{TaskName}\" /TR \"{tr}\" /SC ONLOGON /RL HIGHEST /F",
                    requireElevation: !isCurrentlyAdmin);
            }

            if (IsElevatedStartupTaskPresent())
            {
                var delResult = RunSchtasks(
                    $"/Delete /TN \"{TaskName}\" /F",
                    requireElevation: !isCurrentlyAdmin);
                if (!delResult.Success)
                    return delResult;
            }

            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null)
                return new StartupResult(false, ErrorMessage: "לא ניתן לפתוח את מפתח הרישום להפעלה אוטומטית.");

            if (enabled)
                key.SetValue(AppValueName, $"\"{exePath}\"{args}");
            else
                key.DeleteValue(AppValueName, throwOnMissingValue: false);

            return new StartupResult(true);
        }
        catch (Exception ex)
        {
            return new StartupResult(false, ErrorMessage: ex.Message);
        }
    }

    private static StartupResult RunSchtasks(string arguments, bool requireElevation)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", arguments);
            if (requireElevation)
            {
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.WindowStyle = ProcessWindowStyle.Hidden;
            }
            else
            {
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.RedirectStandardError = true;
                psi.RedirectStandardOutput = true;
            }

            using var p = Process.Start(psi);
            if (p is null)
                return new StartupResult(false, ErrorMessage: "לא ניתן להפעיל את מתזמן המשימות (schtasks).");

            string err = string.Empty;
            if (!requireElevation)
                err = p.StandardError.ReadToEnd().Trim();

            p.WaitForExit(15_000);
            if (!p.HasExited)
                return new StartupResult(false, ErrorMessage: "פג תוקף ההמתנה למתזמן המשימות.");

            if (p.ExitCode == 0)
                return new StartupResult(true);

            return new StartupResult(false, ErrorMessage: string.IsNullOrEmpty(err)
                ? $"מתזמן המשימות החזיר קוד שגיאה {p.ExitCode}."
                : err);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new StartupResult(false, UserCancelled: true, ErrorMessage: "הפעולה בוטלה בחלון אישור המנהל (UAC).");
        }
        catch (Exception ex)
        {
            return new StartupResult(false, ErrorMessage: ex.Message);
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

