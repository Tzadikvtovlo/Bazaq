using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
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

    public static void SyncStartupPathSilently(bool startWithWindows, bool startMinimized, bool startAsAdmin, bool isCurrentlyAdmin)
    {
        if (!startWithWindows) return;
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exePath)) return;

        try
        {
            if (!startAsAdmin)
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
                if (key is null) return;
                string desired = startMinimized ? $"\"{exePath}\" --minimized" : $"\"{exePath}\"";
                string? current = key.GetValue(AppValueName) as string;
                if (!string.Equals(current, desired, StringComparison.OrdinalIgnoreCase))
                    key.SetValue(AppValueName, desired);
            }
            else if (isCurrentlyAdmin && !IsElevatedStartupTaskPresent())
            {
                SetStartup(true, startMinimized, true, true);
            }
        }
        catch
        {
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
                return CreateElevatedTaskFromXml(exePath, startMinimized, requireElevation: !isCurrentlyAdmin);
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

    private static StartupResult CreateElevatedTaskFromXml(string exePath, bool startMinimized, bool requireElevation)
    {
        string tempXml = Path.Combine(Path.GetTempPath(), $"BazaqTask_{Guid.NewGuid():N}.xml");
        try
        {
            string userId = GetCurrentUserIdentifier();
            string workDir = Path.GetDirectoryName(exePath) ?? string.Empty;
            string escapedCmd = SecurityElement.Escape(exePath) ?? exePath;
            string escapedUser = SecurityElement.Escape(userId) ?? userId;
            string escapedWorkDir = SecurityElement.Escape(workDir) ?? string.Empty;
            string argsXml = startMinimized ? "      <Arguments>--minimized</Arguments>\r\n" : string.Empty;
            string workDirXml = string.IsNullOrEmpty(escapedWorkDir)
                ? string.Empty
                : $"      <WorkingDirectory>{escapedWorkDir}</WorkingDirectory>\r\n";

            string xml =
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo>\r\n" +
                "    <Description>Bazaq Instant File Search (Elevated Auto-Start)</Description>\r\n" +
                "  </RegistrationInfo>\r\n" +
                "  <Triggers>\r\n" +
                "    <LogonTrigger>\r\n" +
                "      <Enabled>true</Enabled>\r\n" +
                $"      <UserId>{escapedUser}</UserId>\r\n" +
                "      <Delay>PT3S</Delay>\r\n" +
                "    </LogonTrigger>\r\n" +
                "  </Triggers>\r\n" +
                "  <Principals>\r\n" +
                "    <Principal id=\"Author\">\r\n" +
                $"      <UserId>{escapedUser}</UserId>\r\n" +
                "      <LogonType>InteractiveToken</LogonType>\r\n" +
                "      <RunLevel>HighestAvailable</RunLevel>\r\n" +
                "    </Principal>\r\n" +
                "  </Principals>\r\n" +
                "  <Settings>\r\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                "    <AllowHardTerminate>false</AllowHardTerminate>\r\n" +
                "    <StartWhenAvailable>true</StartWhenAvailable>\r\n" +
                "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
                "    <IdleSettings>\r\n" +
                "      <StopOnIdleEnd>false</StopOnIdleEnd>\r\n" +
                "      <RestartOnIdle>false</RestartOnIdle>\r\n" +
                "    </IdleSettings>\r\n" +
                "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                "    <Enabled>true</Enabled>\r\n" +
                "    <Hidden>false</Hidden>\r\n" +
                "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n" +
                "    <WakeToRun>false</WakeToRun>\r\n" +
                "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                "    <Priority>7</Priority>\r\n" +
                "  </Settings>\r\n" +
                "  <Actions Context=\"Author\">\r\n" +
                "    <Exec>\r\n" +
                $"      <Command>{escapedCmd}</Command>\r\n" +
                argsXml +
                workDirXml +
                "    </Exec>\r\n" +
                "  </Actions>\r\n" +
                "</Task>\r\n";

            File.WriteAllText(tempXml, xml, Encoding.Unicode);

            return RunSchtasks(
                $"/Create /TN \"{TaskName}\" /XML \"{tempXml}\" /F",
                requireElevation: requireElevation);
        }
        finally
        {
            try { if (File.Exists(tempXml)) File.Delete(tempXml); } catch { }
        }
    }

    private static string GetCurrentUserIdentifier()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (!string.IsNullOrEmpty(identity.User?.Value))
                return identity.User.Value;
            if (!string.IsNullOrEmpty(identity.Name))
                return identity.Name;
        }
        catch { }
        return $"{Environment.UserDomainName}\\{Environment.UserName}";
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

