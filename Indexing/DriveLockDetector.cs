using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Bazaq.Native;
using Microsoft.Win32.SafeHandles;

namespace Bazaq.Indexing;

public sealed class DriveLockProcess
{
    public int ProcessId { get; init; }
    public string ProcessName { get; init; } = string.Empty;
    public string FriendlyName { get; init; } = string.Empty;
    public string WindowTitle { get; init; } = string.Empty;
    public string ExecutablePath { get; init; } = string.Empty;
    public List<string> LockedPaths { get; } = new();

    public string HeaderDisplay =>
        string.IsNullOrWhiteSpace(WindowTitle)
            ? $"{FriendlyName}  ({ProcessName}, PID {ProcessId})"
            : $"{FriendlyName} — {WindowTitle}  (PID {ProcessId})";

    public string PathsSummary => LockedPaths.Count switch
    {
        0 => string.Empty,
        1 => LockedPaths[0],
        2 => $"{LockedPaths[0]}\n{LockedPaths[1]}",
        _ => $"{LockedPaths[0]}\n{LockedPaths[1]}\n(+{LockedPaths.Count - 2} פריטים נוספים)"
    };
}

public static class DriveLockDetector
{
    public static List<DriveLockProcess> FindLockingProcesses(char driveLetter, int timeoutMs = 2200)
    {
        driveLetter = char.ToUpperInvariant(driveLetter);
        var task = Task.Run(() => ScanHandlesInternal(driveLetter, timeoutMs));
        if (task.Wait(timeoutMs + 300))
            return task.Result;
        return new List<DriveLockProcess>();
    }

    private static List<DriveLockProcess> ScanHandlesInternal(char driveLetter, int timeoutMs)
    {
        var results = new Dictionary<int, DriveLockProcess>();
        string drivePrefix = $"{driveLetter}:\\";
        string driveRootNoSlash = $"{driveLetter}:";

        string? ntDevicePrefix = ResolveNtDevicePrefix(driveRootNoSlash);

        string sentinelPath = Environment.ProcessPath ?? Path.GetTempPath();
        using SafeFileHandle sentinelHandle = Win32Native.CreateFileW(
            sentinelPath,
            0,
            Win32Native.FILE_SHARE_READ | Win32Native.FILE_SHARE_WRITE | Win32Native.FILE_SHARE_DELETE,
            IntPtr.Zero,
            Win32Native.OPEN_EXISTING,
            Win32Native.FILE_FLAG_BACKUP_SEMANTICS,
            IntPtr.Zero);

        int myPid = Environment.ProcessId;
        ulong sentinelVal = sentinelHandle.IsInvalid ? 0 : (ulong)sentinelHandle.DangerousGetHandle().ToInt64();

        IntPtr buf = IntPtr.Zero;
        int bufSize = 1024 * 1024;
        try
        {
            while (true)
            {
                buf = Marshal.AllocHGlobal(bufSize);
                uint status = Win32Native.NtQuerySystemInformation(
                    Win32Native.SystemExtendedHandleInformation,
                    buf,
                    bufSize,
                    out int retLen);

                if (status == Win32Native.STATUS_INFO_LENGTH_MISMATCH)
                {
                    Marshal.FreeHGlobal(buf);
                    buf = IntPtr.Zero;
                    bufSize = Math.Max(retLen + 131072, bufSize * 2);
                    if (bufSize > 64 * 1024 * 1024)
                        return new List<DriveLockProcess>();
                    continue;
                }

                if (status != 0)
                    return new List<DriveLockProcess>();

                break;
            }

            long handleCountLong = Marshal.ReadIntPtr(buf).ToInt64();
            if (handleCountLong <= 0)
                return new List<DriveLockProcess>();

            int entrySize = Marshal.SizeOf<Win32Native.SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>();
            int headerSize = IntPtr.Size * 2;
            long maxEntries = Math.Min(handleCountLong, (bufSize - headerSize) / (long)entrySize);

            ushort? fileTypeIndex = null;
            if (sentinelVal != 0)
            {
                IntPtr p = IntPtr.Add(buf, headerSize);
                for (long i = 0; i < maxEntries; i++)
                {
                    var entry = Marshal.PtrToStructure<Win32Native.SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>(p);
                    if ((int)entry.UniqueProcessId.ToUInt64() == myPid &&
                        entry.HandleValue.ToUInt64() == sentinelVal)
                    {
                        fileTypeIndex = entry.ObjectTypeIndex;
                        break;
                    }
                    p = IntPtr.Add(p, entrySize);
                }
            }

            var procHandleCache = new Dictionary<int, SafeProcessHandle?>();
            var sw = Stopwatch.StartNew();
            IntPtr currentProc = Win32Native.GetCurrentProcess();
            var pathSb = new StringBuilder(1024);

            try
            {
                IntPtr ptr = IntPtr.Add(buf, headerSize);
                for (long i = 0; i < maxEntries; i++)
                {
                    if ((i & 0x3FF) == 0 && sw.ElapsedMilliseconds > timeoutMs)
                        break;

                    var entry = Marshal.PtrToStructure<Win32Native.SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>(ptr);
                    ptr = IntPtr.Add(ptr, entrySize);

                    if (fileTypeIndex.HasValue && entry.ObjectTypeIndex != fileTypeIndex.Value)
                        continue;

                    int pid = (int)entry.UniqueProcessId.ToUInt64();
                    if (pid <= 4 || pid == myPid)
                        continue;

                    if (entry.GrantedAccess is 0x0012019F or 0x001A019F or 0x00120189)
                        continue;

                    if (!procHandleCache.TryGetValue(pid, out SafeProcessHandle? hProc))
                    {
                        hProc = Win32Native.OpenProcess(
                            Win32Native.PROCESS_DUP_HANDLE | Win32Native.PROCESS_QUERY_LIMITED_INFORMATION,
                            false,
                            pid);
                        if (hProc.IsInvalid)
                        {
                            hProc.Dispose();
                            hProc = null;
                        }
                        procHandleCache[pid] = hProc;
                    }

                    if (hProc is null)
                        continue;

                    if (!Win32Native.DuplicateHandle(
                            hProc.DangerousGetHandle(),
                            new IntPtr(unchecked((long)entry.HandleValue.ToUInt64())),
                            currentProc,
                            out SafeFileHandle dupHandle,
                            0,
                            false,
                            0))
                    {
                        continue;
                    }

                    using (dupHandle)
                    {
                        if (Win32Native.GetFileType(dupHandle) != Win32Native.FILE_TYPE_DISK)
                            continue;

                        string? matchedPath = ResolveDrivePath(dupHandle, drivePrefix, driveRootNoSlash, ntDevicePrefix, pathSb);
                        if (matchedPath is null)
                            continue;

                        if (!results.TryGetValue(pid, out DriveLockProcess? procInfo))
                        {
                            procInfo = CreateProcessInfo(pid);
                            results[pid] = procInfo;
                        }

                        if (!procInfo.LockedPaths.Contains(matchedPath, StringComparer.OrdinalIgnoreCase) &&
                            procInfo.LockedPaths.Count < 15)
                        {
                            procInfo.LockedPaths.Add(matchedPath);
                        }
                    }
                }
            }
            finally
            {
                foreach (var h in procHandleCache.Values)
                    h?.Dispose();
            }
        }
        catch
        {
            // Ignore unexpected native enumeration errors gracefully
        }
        finally
        {
            if (buf != IntPtr.Zero)
                Marshal.FreeHGlobal(buf);
        }

        return results.Values
            .OrderByDescending(x => !string.IsNullOrWhiteSpace(x.WindowTitle))
            .ThenBy(x => x.FriendlyName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static string? ResolveDrivePath(
        SafeFileHandle dupHandle,
        string drivePrefix,
        string driveRootNoSlash,
        string? ntDevicePrefix,
        StringBuilder pathSb)
    {
        pathSb.Clear();
        uint len = Win32Native.GetFinalPathNameByHandleW(dupHandle, pathSb, (uint)pathSb.Capacity, Win32Native.VOLUME_NAME_DOS);
        if (len > 0 && len < pathSb.Capacity)
        {
            string p = pathSb.ToString();
            if (p.StartsWith(@"\\?\", StringComparison.Ordinal))
                p = p[4..];

            if (p.StartsWith(drivePrefix, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p, driveRootNoSlash, StringComparison.OrdinalIgnoreCase))
            {
                return p.Length == 2 ? drivePrefix : p;
            }
            return null;
        }

        if (!string.IsNullOrEmpty(ntDevicePrefix))
        {
            IntPtr nameBuf = Marshal.AllocHGlobal(2048);
            try
            {
                if (Win32Native.NtQueryObject(dupHandle.DangerousGetHandle(), Win32Native.ObjectNameInformation, nameBuf, 2048, out _) == 0)
                {
                    var us = Marshal.PtrToStructure<Win32Native.UNICODE_STRING>(nameBuf);
                    if (us.Length > 0 && us.Buffer != IntPtr.Zero)
                    {
                        string ntName = Marshal.PtrToStringUni(us.Buffer, us.Length / 2);
                        if (ntName.Equals(ntDevicePrefix, StringComparison.OrdinalIgnoreCase))
                            return drivePrefix;
                        if (ntName.StartsWith(ntDevicePrefix + "\\", StringComparison.OrdinalIgnoreCase))
                            return driveRootNoSlash + ntName[ntDevicePrefix.Length..];
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(nameBuf);
            }
        }

        return null;
    }

    private static string? ResolveNtDevicePrefix(string driveRootNoSlash)
    {
        var sb = new StringBuilder(512);
        uint n = Win32Native.QueryDosDeviceW(driveRootNoSlash, sb, (uint)sb.Capacity);
        if (n == 0) return null;
        string raw = sb.ToString();
        int nullIdx = raw.IndexOf(char.MinValue);
        return nullIdx > 0 ? raw[..nullIdx] : raw;
    }

    private static DriveLockProcess CreateProcessInfo(int pid)
    {
        string procName = $"PID {pid}";
        string friendly = procName;
        string title = string.Empty;
        string exePath = string.Empty;

        try
        {
            using var proc = Process.GetProcessById(pid);
            procName = proc.ProcessName;
            friendly = TranslateWellKnownProcessName(procName);

            try
            {
                title = proc.MainWindowTitle?.Trim() ?? string.Empty;
            }
            catch { }

            try
            {
                exePath = proc.MainModule?.FileName ?? string.Empty;
                if (!string.IsNullOrEmpty(exePath) && friendly == procName)
                {
                    string? desc = FileVersionInfo.GetVersionInfo(exePath).FileDescription?.Trim();
                    if (!string.IsNullOrWhiteSpace(desc))
                        friendly = desc;
                }
            }
            catch { }
        }
        catch { }

        return new DriveLockProcess
        {
            ProcessId = pid,
            ProcessName = procName,
            FriendlyName = friendly,
            WindowTitle = title,
            ExecutablePath = exePath
        };
    }

    private static string TranslateWellKnownProcessName(string procName) => procName.ToLowerInvariant() switch
    {
        "explorer" => "סייר הקבצים (Windows Explorer)",
        "winword" => "Microsoft Word",
        "excel" => "Microsoft Excel",
        "powerpnt" => "Microsoft PowerPoint",
        "acrord32" or "acrobat" => "Adobe Acrobat Reader",
        "notepad" => "פנקס רשימות (Notepad)",
        "notepad++" => "Notepad++",
        "code" => "Visual Studio Code",
        "cmd" => "שורת הפקודה (CMD)",
        "powershell" or "pwsh" => "PowerShell",
        "windowsterminal" => "Windows Terminal",
        "chrome" => "Google Chrome",
        "msedge" => "Microsoft Edge",
        "firefox" => "Mozilla Firefox",
        _ => procName
    };
}

