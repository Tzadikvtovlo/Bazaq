using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Bazaq.Models;
using Bazaq.Native;
using Microsoft.Win32.SafeHandles;

namespace Bazaq.Indexing;

public sealed class MftScanResult
{
    public required FileEntry[] Entries { get; init; }
    public required Dictionary<ulong, FileEntry> FrnMap { get; init; }
    public ulong UsnJournalId { get; init; }
    public long NextUsn { get; init; }
    public bool HasJournal { get; init; }
}

internal static class NtfsMftScanner
{
    private readonly struct RawRecord
    {
        public readonly ulong Frn;
        public readonly ulong ParentFrn;
        public readonly string Name;
        public readonly bool IsDirectory;
        public readonly bool IsHidden;

        public RawRecord(ulong frn, ulong parentFrn, string name, bool isDirectory, bool isHidden)
        {
            Frn = frn;
            ParentFrn = parentFrn;
            Name = name;
            IsDirectory = isDirectory;
            IsHidden = isHidden;
        }
    }

    private readonly struct DirResolved
    {
        public readonly string Path;
        public readonly bool IsHidden;
        public readonly bool IsExcluded;

        public DirResolved(string path, bool isHidden, bool isExcluded)
        {
            Path = path;
            IsHidden = isHidden;
            IsExcluded = isExcluded;
        }
    }

    public static bool IsPathExcluded(string fullPath, string[] excludedNormalized)
    {
        if (excludedNormalized.Length == 0) return false;
        for (int i = 0; i < excludedNormalized.Length; i++)
        {
            string ex = excludedNormalized[i];
            if (fullPath.Equals(ex, StringComparison.OrdinalIgnoreCase))
                return true;
            if (fullPath.Length > ex.Length &&
                fullPath.StartsWith(ex, StringComparison.OrdinalIgnoreCase) &&
                fullPath[ex.Length] == '\\')
                return true;
        }
        return false;
    }

    public static string[] NormalizeExcludedForDrive(IEnumerable<string> excludedFolders, char driveLetter)
    {
        var list = new List<string>();
        foreach (string raw in excludedFolders)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string trimmed = raw.Trim().TrimEnd('\\');
            if (trimmed.Length == 2 && trimmed[1] == ':') continue;
            if (trimmed.Length >= 2 && trimmed[1] == ':')
            {
                if (char.ToUpperInvariant(trimmed[0]) == char.ToUpperInvariant(driveLetter))
                    list.Add(trimmed);
            }
        }
        return list.ToArray();
    }

    public static unsafe MftScanResult ScanDrive(char driveLetter, string[] excludedForDrive, CancellationToken ct)
    {
        string volumePath = $"\\\\.\\{driveLetter}:";
        using SafeFileHandle volumeHandle = Win32Native.CreateFileW(
            volumePath,
            Win32Native.GENERIC_READ,
            Win32Native.FILE_SHARE_READ | Win32Native.FILE_SHARE_WRITE | Win32Native.FILE_SHARE_DELETE,
            IntPtr.Zero,
            Win32Native.OPEN_EXISTING,
            0,
            IntPtr.Zero);

        if (volumeHandle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            throw new UnauthorizedAccessException($"Cannot open volume {driveLetter}: (Win32 error {err}).");
        }

        ulong journalId = 0;
        long nextUsn = 0;
        bool hasJournal = Win32Native.DeviceIoControl(
            volumeHandle,
            Win32Native.FSCTL_QUERY_USN_JOURNAL,
            IntPtr.Zero,
            0,
            out Win32Native.USN_JOURNAL_DATA_V0 journalData,
            Marshal.SizeOf<Win32Native.USN_JOURNAL_DATA_V0>(),
            out _,
            IntPtr.Zero);

        if (hasJournal)
        {
            journalId = journalData.UsnJournalID;
            nextUsn = journalData.NextUsn;
        }

        var dirNodes = new Dictionary<ulong, RawRecord>(32768);
        var fileNodes = new List<RawRecord>(131072);

        const int bufferSize = 256 * 1024;
        byte[] buffer = new byte[bufferSize];
        var enumData = new Win32Native.MFT_ENUM_DATA_V0
        {
            StartFileReferenceNumber = 0,
            LowUsn = 0,
            HighUsn = long.MaxValue
        };

        fixed (byte* pBuffer = buffer)
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();

                bool ok = Win32Native.DeviceIoControl(
                    volumeHandle,
                    Win32Native.FSCTL_ENUM_USN_DATA,
                    ref enumData,
                    sizeof(Win32Native.MFT_ENUM_DATA_V0),
                    (IntPtr)pBuffer,
                    bufferSize,
                    out int bytesReturned,
                    IntPtr.Zero);

                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == Win32Native.ERROR_HANDLE_EOF)
                        break;
                    throw new IOException($"FSCTL_ENUM_USN_DATA failed on {driveLetter}: (Win32 error {err}).");
                }

                if (bytesReturned <= 8)
                    break;

                ulong nextFrn = *(ulong*)pBuffer;
                int offset = 8;

                while (offset + 60 <= bytesReturned)
                {
                    byte* rec = pBuffer + offset;
                    uint recordLen = *(uint*)rec;
                    if (recordLen == 0 || offset + recordLen > bytesReturned)
                        break;

                    ulong frn = *(ulong*)(rec + 8);
                    ulong parentFrn = *(ulong*)(rec + 16);
                    uint attrs = *(uint*)(rec + 52);
                    ushort nameLen = *(ushort*)(rec + 56);
                    ushort nameOffset = *(ushort*)(rec + 58);

                    if (nameLen > 0 && offset + nameOffset + nameLen <= bytesReturned)
                    {
                        string name = new string((char*)(rec + nameOffset), 0, nameLen / 2);
                        if (name != "." && name != "..")
                        {
                            bool isDir = (attrs & Win32Native.FILE_ATTRIBUTE_DIRECTORY) != 0;
                            bool isHidden = (attrs & Win32Native.FILE_ATTRIBUTE_HIDDEN) != 0;
                            var raw = new RawRecord(frn, parentFrn, name, isDir, isHidden);
                            if (isDir)
                                dirNodes[frn] = raw;
                            else
                                fileNodes.Add(raw);
                        }
                    }

                    offset += (int)recordLen;
                }

                enumData.StartFileReferenceNumber = nextFrn;
            }
        }

        string rootPath = $"{driveLetter}:\\";
        var dirCache = new Dictionary<ulong, DirResolved>(dirNodes.Count + 16);
        var entries = new List<FileEntry>(dirNodes.Count + fileNodes.Count);
        var frnMap = new Dictionary<ulong, FileEntry>(dirNodes.Count + fileNodes.Count);

        DirResolved? ResolveDir(ulong frn, int depth = 0)
        {
            if ((frn & 0x0000FFFFFFFFFFFFUL) == 5UL)
                return new DirResolved(rootPath, false, false);

            if (dirCache.TryGetValue(frn, out DirResolved cached))
                return cached;

            if (depth > 128)
                return null;

            if (!dirNodes.TryGetValue(frn, out RawRecord dirRec))
                return null;

            DirResolved? parent = ResolveDir(dirRec.ParentFrn, depth + 1);
            if (parent is null)
                return null;

            if (parent.Value.IsExcluded)
            {
                var excl = new DirResolved(string.Empty, true, true);
                dirCache[frn] = excl;
                return excl;
            }

            string fullDirPath = parent.Value.Path.EndsWith('\\')
                ? string.Concat(parent.Value.Path, dirRec.Name)
                : string.Concat(parent.Value.Path, "\\", dirRec.Name);

            bool isExcl = IsPathExcluded(fullDirPath, excludedForDrive);
            var resolved = new DirResolved(fullDirPath, dirRec.IsHidden || parent.Value.IsHidden, isExcl);
            dirCache[frn] = resolved;
            return resolved;
        }

        foreach (var kvp in dirNodes)
        {
            ct.ThrowIfCancellationRequested();
            RawRecord d = kvp.Value;
            if ((d.ParentFrn & 0x0000FFFFFFFFFFFFUL) == 5UL && d.Name.StartsWith('$'))
                continue;

            DirResolved? parent = ResolveDir(d.ParentFrn);
            if (parent is null || parent.Value.IsExcluded)
                continue;

            string dirFullPath = parent.Value.Path.EndsWith('\\')
                ? string.Concat(parent.Value.Path, d.Name)
                : string.Concat(parent.Value.Path, "\\", d.Name);
            if (IsPathExcluded(dirFullPath, excludedForDrive))
                continue;

            bool hidden = d.IsHidden || parent.Value.IsHidden;
            var entry = new FileEntry(d.Name, parent.Value.Path, -1, 0, d.Frn, true, driveLetter, hidden);
            entries.Add(entry);
            frnMap[d.Frn] = entry;
        }

        foreach (RawRecord f in fileNodes)
        {
            ct.ThrowIfCancellationRequested();
            if ((f.ParentFrn & 0x0000FFFFFFFFFFFFUL) == 5UL && f.Name.StartsWith('$'))
                continue;

            DirResolved? parent = ResolveDir(f.ParentFrn);
            if (parent is null || parent.Value.IsExcluded)
                continue;

            bool hidden = f.IsHidden || parent.Value.IsHidden;
            var entry = new FileEntry(f.Name, parent.Value.Path, -2, 0, f.Frn, false, driveLetter, hidden);
            entries.Add(entry);
            frnMap[f.Frn] = entry;
        }

        return new MftScanResult
        {
            Entries = entries.ToArray(),
            FrnMap = frnMap,
            UsnJournalId = journalId,
            NextUsn = nextUsn,
            HasJournal = hasJournal
        };
    }

    public static void EnrichEntriesOnDemand(IReadOnlyList<FileEntry> entries, CancellationToken ct)
    {
        var pending = new List<FileEntry>();
        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].Size == -2 && !entries[i].IsDirectory)
                pending.Add(entries[i]);
        }
        if (pending.Count == 0) return;

        Parallel.ForEach(
            pending,
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
            entry =>
            {
                if (Win32Native.GetFileAttributesExW(entry.FullPath, 0, out var data))
                {
                    long ft = ((long)data.ftLastWriteTime.dwHighDateTime << 32) | (uint)data.ftLastWriteTime.dwLowDateTime;
                    entry.LastModifiedUtcTicks = ft > 0 ? ft + 504911232000000000L : 0;
                    entry.Size = ((long)data.nFileSizeHigh << 32) | data.nFileSizeLow;
                }
                else
                {
                    entry.Size = 0;
                }
            });
    }

    public static Task EnrichMetadataAsync(
        char driveLetter,
        FileEntry[] snapshot,
        string[] excludedForDrive,
        bool calculateFolderSizes,
        CancellationToken ct,
        Action? onComplete = null)
    {
        return Task.Run(() =>
        {
            var byDir = new Dictionary<string, Dictionary<string, FileEntry>>(
                Math.Max(1024, snapshot.Length / 10),
                StringComparer.OrdinalIgnoreCase);

            foreach (FileEntry e in snapshot)
            {
                if (ct.IsCancellationRequested) return;
                if (!byDir.TryGetValue(e.DirectoryPath, out var map))
                {
                    map = new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
                    byDir[e.DirectoryPath] = map;
                }
                map[e.Name] = e;
            }

            string root = $"{driveLetter}:\\";
            var queue = new ConcurrentQueue<string>();
            var topDirs = new List<string>();
            ScanDirectoryMetadata(root, byDir, excludedForDrive, topDirs, ct);
            foreach (string td in topDirs)
                queue.Enqueue(td);

            // Keep worker count gentle (2) so spinning HDDs do not thrash
            int workers = 2;
            var tasks = new Task[workers];
            for (int i = 0; i < workers; i++)
            {
                tasks[i] = Task.Run(() =>
                {
                    var localSubDirs = new List<string>(32);
                    while (!ct.IsCancellationRequested && queue.TryDequeue(out string? dir))
                    {
                        localSubDirs.Clear();
                        ScanDirectoryMetadata(dir, byDir, excludedForDrive, localSubDirs, ct);
                        foreach (string sub in localSubDirs)
                            queue.Enqueue(sub);
                    }
                }, ct);
            }

            try
            {
                Task.WaitAll(tasks, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            foreach (FileEntry e in snapshot)
            {
                if (e.Size == -2)
                    e.Size = e.IsDirectory ? -1 : 0;
            }

            if (calculateFolderSizes && !ct.IsCancellationRequested)
            {
                ComputeFolderSizes(snapshot);
            }

            onComplete?.Invoke();
        }, ct);
    }

    public static void ComputeFolderSizes(FileEntry[] snapshot)
    {
        var dirSizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var dirEntries = new List<FileEntry>();

        foreach (FileEntry e in snapshot)
        {
            if (e.IsDirectory)
            {
                dirEntries.Add(e);
            }
            else if (e.Size > 0)
            {
                string? cur = e.DirectoryPath;
                while (!string.IsNullOrEmpty(cur))
                {
                    dirSizes.TryGetValue(cur, out long existing);
                    dirSizes[cur] = existing + e.Size;

                    if (cur.Length <= 3) break;
                    int slash = cur.LastIndexOf('\\');
                    cur = slash <= 2 ? cur[..3] : cur[..slash];
                }
            }
        }

        foreach (FileEntry d in dirEntries)
        {
            d.Size = dirSizes.TryGetValue(d.FullPath, out long sz) ? sz : 0;
        }
    }

    private static unsafe void ScanDirectoryMetadata(
        string directoryPath,
        Dictionary<string, Dictionary<string, FileEntry>> byDir,
        string[] excludedForDrive,
        List<string> subDirsOut,
        CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return;
        if (IsPathExcluded(directoryPath.TrimEnd('\\'), excludedForDrive)) return;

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

        byDir.TryGetValue(directoryPath, out var folderFiles);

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

                long fileTime = ((long)findData.ftLastWriteTime.dwHighDateTime << 32) |
                                (uint)findData.ftLastWriteTime.dwLowDateTime;
                long utcTicks = fileTime > 0 ? fileTime + 504911232000000000L : 0;

                if (folderFiles is not null && folderFiles.TryGetValue(name, out FileEntry? entry))
                {
                    entry.LastModifiedUtcTicks = utcTicks;
                    if (!isDir)
                        entry.Size = ((long)findData.nFileSizeHigh << 32) | findData.nFileSizeLow;
                }

                if (isDir && !isReparse)
                {
                    string childPath = directoryPath.EndsWith('\\')
                        ? string.Concat(directoryPath, name)
                        : string.Concat(directoryPath, "\\", name);
                    if (!IsPathExcluded(childPath, excludedForDrive))
                        subDirsOut.Add(childPath);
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
