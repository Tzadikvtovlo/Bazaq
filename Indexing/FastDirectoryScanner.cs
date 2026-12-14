using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Bazaq.Models;
using Bazaq.Native;

namespace Bazaq.Indexing;

internal static class FastDirectoryScanner
{
    public static FileEntry[] ScanDrive(
        char driveLetter,
        bool isRemovable,
        string[] excludedForDrive,
        bool calculateFolderSizes,
        CancellationToken ct)
    {
        string root = $"{driveLetter}:\\";
        var bag = new ConcurrentBag<FileEntry>();
        var queue = new ConcurrentQueue<(string Path, bool ParentHidden)>();

        var rootEntries = new List<FileEntry>(64);
        var topSubDirs = new List<(string Path, bool ParentHidden)>(32);
        ScanSingleDirectory(root, driveLetter, false, excludedForDrive, rootEntries, topSubDirs, ct);
        foreach (var e in rootEntries) bag.Add(e);
        foreach (var d in topSubDirs) queue.Enqueue(d);

        int workers = isRemovable
            ? 2
            : Math.Clamp(Environment.ProcessorCount, 2, 6);

        var tasks = new Task[workers];
        for (int i = 0; i < workers; i++)
        {
            tasks[i] = Task.Run(() =>
            {
                var localEntries = new List<FileEntry>(64);
                var localSubDirs = new List<(string Path, bool ParentHidden)>(16);
                while (!ct.IsCancellationRequested && queue.TryDequeue(out var dir))
                {
                    localEntries.Clear();
                    localSubDirs.Clear();
                    ScanSingleDirectory(dir.Path, driveLetter, dir.ParentHidden, excludedForDrive, localEntries, localSubDirs, ct);
                    foreach (var e in localEntries)
                        bag.Add(e);
                    foreach (var s in localSubDirs)
                        queue.Enqueue(s);
                }
            }, ct);
        }

        Task.WaitAll(tasks, ct);
        var result = bag.ToArray();

        if (calculateFolderSizes && !ct.IsCancellationRequested)
        {
            NtfsMftScanner.ComputeFolderSizes(result);
        }

        return result;
    }

    private static unsafe void ScanSingleDirectory(
        string directoryPath,
        char driveLetter,
        bool parentHidden,
        string[] excludedForDrive,
        List<FileEntry> entriesOut,
        List<(string Path, bool ParentHidden)> subDirsOut,
        CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return;
        if (NtfsMftScanner.IsPathExcluded(directoryPath.TrimEnd('\\'), excludedForDrive)) return;

        string pattern = directoryPath.EndsWith('\\')
            ? string.Concat(directoryPath, "*")
            : string.Concat(directoryPath, "\\*");

        IntPtr hFind = Win32Native.FindFirstFileExW(
            pattern,
            Win32Native.FindExInfoBasic,
            out Win32Native.WIN32_FIND_DATAW findData,
            Win32Native.FindExSearchNameMatch,
            IntPtr.Zero,
            Win32Native.FIND_FIRST_EX_LARGE_FETCH);

        if (hFind == IntPtr.Zero || hFind == new IntPtr(-1))
            return;

        try
        {
            do
            {
                if (ct.IsCancellationRequested) break;

                string name = new string(findData.cFileName);
                if (name == "." || name == "..")
                    continue;

                bool isDir = (findData.dwFileAttributes & Win32Native.FILE_ATTRIBUTE_DIRECTORY) != 0;
                bool isReparse = (findData.dwFileAttributes & Win32Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0;
                bool isHidden = parentHidden || (findData.dwFileAttributes & Win32Native.FILE_ATTRIBUTE_HIDDEN) != 0;

                long fileTime = ((long)findData.ftLastWriteTime.dwHighDateTime << 32) |
                                (uint)findData.ftLastWriteTime.dwLowDateTime;
                long utcTicks = fileTime > 0 ? fileTime + 504911232000000000L : 0;
                long size = isDir
                    ? -1
                    : ((long)findData.nFileSizeHigh << 32) | findData.nFileSizeLow;

                if (isDir)
                {
                    string childPath = directoryPath.EndsWith('\\')
                        ? string.Concat(directoryPath, name)
                        : string.Concat(directoryPath, "\\", name);
                    if (NtfsMftScanner.IsPathExcluded(childPath, excludedForDrive))
                        continue;

                    entriesOut.Add(new FileEntry(name, directoryPath, size, utcTicks, 0, true, driveLetter, isHidden));
                    if (!isReparse)
                        subDirsOut.Add((childPath, isHidden));
                }
                else
                {
                    entriesOut.Add(new FileEntry(name, directoryPath, size, utcTicks, 0, false, driveLetter, isHidden));
                }
            }
            while (Win32Native.FindNextFileW(hFind, out findData));
        }
        finally
        {
            Win32Native.FindClose(hFind);
        }
    }
}
