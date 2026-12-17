using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Bazaq.Models;
using Bazaq.Native;
using Microsoft.Win32.SafeHandles;

namespace Bazaq.Indexing;

internal sealed class UsnJournalWatcher : IDisposable
{
    private readonly char _driveLetter;
    private readonly ulong _journalId;
    private long _nextUsn;
    private readonly Dictionary<ulong, FileEntry> _frnMap;
    private readonly string[] _excludedForDrive;
    private readonly Action<char, FileEntry[]> _onSnapshotChanged;
    private readonly CancellationTokenSource _cts = new();
    private Task? _watchTask;
    private volatile bool _disposed;

    public UsnJournalWatcher(
        char driveLetter,
        ulong journalId,
        long nextUsn,
        Dictionary<ulong, FileEntry> frnMap,
        string[] excludedForDrive,
        Action<char, FileEntry[]> onSnapshotChanged)
    {
        _driveLetter = char.ToUpperInvariant(driveLetter);
        _journalId = journalId;
        _nextUsn = nextUsn;
        _frnMap = frnMap;
        _excludedForDrive = excludedForDrive ?? Array.Empty<string>();
        _onSnapshotChanged = onSnapshotChanged;
    }

    public void Start()
    {
        if (_disposed) return;
        _watchTask = Task.Run(WatchLoopAsync);
    }

    private async Task WatchLoopAsync()
    {
        string volumePath = $@"\\.\{_driveLetter}:";
        SafeFileHandle? handle = Win32Native.CreateFileW(
            volumePath,
            Win32Native.GENERIC_READ,
            Win32Native.FILE_SHARE_READ | Win32Native.FILE_SHARE_WRITE | Win32Native.FILE_SHARE_DELETE,
            IntPtr.Zero,
            Win32Native.OPEN_EXISTING,
            0,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            handle.Dispose();
            return;
        }

        const int bufferSize = 64 * 1024;
        byte[] buffer = new byte[bufferSize];

        try
        {
            while (!_cts.Token.IsCancellationRequested)
            {
                await Task.Delay(300, _cts.Token).ConfigureAwait(false);
                if (_cts.Token.IsCancellationRequested) break;

                bool dirty = ReadPendingRecords(handle, buffer, bufferSize);
                if (dirty)
                {
                    FileEntry[] snapshot;
                    lock (_frnMap)
                    {
                        snapshot = new FileEntry[_frnMap.Count];
                        _frnMap.Values.CopyTo(snapshot, 0);
                    }
                    _onSnapshotChanged(_driveLetter, snapshot);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
        catch
        {
            // Stop silently if drive journal becomes unavailable
        }
        finally
        {
            handle.Dispose();
        }
    }

    private unsafe bool ReadPendingRecords(SafeFileHandle handle, byte[] buffer, int bufferSize)
    {
        bool anyChange = false;
        string rootPath = $"{_driveLetter}:\\";

        for (int iter = 0; iter < 16; iter++)
        {
            var readData = new Win32Native.READ_USN_JOURNAL_DATA_V0
            {
                StartUsn = _nextUsn,
                ReasonMask = Win32Native.USN_REASON_FILE_CREATE |
                             Win32Native.USN_REASON_FILE_DELETE |
                             Win32Native.USN_REASON_RENAME_NEW_NAME |
                             Win32Native.USN_REASON_DATA_EXTEND |
                             Win32Native.USN_REASON_DATA_OVERWRITE |
                             Win32Native.USN_REASON_DATA_TRUNCATION |
                             Win32Native.USN_REASON_CLOSE,
                ReturnOnlyOnClose = 0,
                Timeout = 0,
                BytesToWaitFor = 0,
                UsnJournalID = _journalId
            };

            fixed (byte* pBuffer = buffer)
            {
                bool ok = Win32Native.DeviceIoControl(
                    handle,
                    Win32Native.FSCTL_READ_USN_JOURNAL,
                    ref readData,
                    sizeof(Win32Native.READ_USN_JOURNAL_DATA_V0),
                    (IntPtr)pBuffer,
                    bufferSize,
                    out int bytesReturned,
                    IntPtr.Zero);

                if (!ok || bytesReturned <= 8)
                    break;

                long nextUsn = *(long*)pBuffer;
                if (bytesReturned == 8)
                {
                    _nextUsn = nextUsn;
                    break;
                }

                int offset = 8;
                lock (_frnMap)
                {
                    while (offset + 60 <= bytesReturned)
                    {
                        byte* rec = pBuffer + offset;
                        uint recordLen = *(uint*)rec;
                        if (recordLen == 0 || offset + recordLen > bytesReturned)
                            break;

                        ulong frn = *(ulong*)(rec + 8);
                        ulong parentFrn = *(ulong*)(rec + 16);
                        uint reason = *(uint*)(rec + 40);
                        uint attrs = *(uint*)(rec + 52);
                        ushort nameLen = *(ushort*)(rec + 56);
                        ushort nameOffset = *(ushort*)(rec + 58);

                        if (nameLen > 0 && offset + nameOffset + nameLen <= bytesReturned)
                        {
                            string name = new string((char*)(rec + nameOffset), 0, nameLen / 2);
                            bool isDir = (attrs & Win32Native.FILE_ATTRIBUTE_DIRECTORY) != 0;
                            bool isHidden = (attrs & Win32Native.FILE_ATTRIBUTE_HIDDEN) != 0;

                            if ((reason & Win32Native.USN_REASON_FILE_DELETE) != 0)
                            {
                                if (RemoveEntryAndDescendants(frn))
                                    anyChange = true;
                            }
                            else if ((reason & (Win32Native.USN_REASON_FILE_CREATE | Win32Native.USN_REASON_RENAME_NEW_NAME)) != 0)
                            {
                                bool isRootDollar = (parentFrn & 0x0000FFFFFFFFFFFFUL) == 5UL && name.StartsWith('$');
                                string? parentDir = isRootDollar ? null : ResolveParentPath(parentFrn, rootPath);
                                string? candidateFullPath = parentDir is null
                                    ? null
                                    : (parentDir.EndsWith('\\')
                                        ? string.Concat(parentDir, name)
                                        : string.Concat(parentDir, "\\", name));

                                if (parentDir is null || candidateFullPath is null || NtfsMftScanner.IsPathExcluded(candidateFullPath, _excludedForDrive))
                                {
                                    // Item moved into $Recycle.Bin or an excluded folder -> remove from index!
                                    if (RemoveEntryAndDescendants(frn))
                                        anyChange = true;
                                }
                                else
                                {
                                    string? oldDirFullPath = null;
                                    if (_frnMap.TryGetValue(frn, out FileEntry? existing) && existing.IsDirectory)
                                        oldDirFullPath = existing.FullPath;

                                    long size = isDir ? -1 : 0;
                                    long ticks = DateTime.UtcNow.Ticks;
                                    if (!isDir)
                                    {
                                        try
                                        {
                                            var fi = new FileInfo(candidateFullPath);
                                            if (fi.Exists)
                                            {
                                                size = fi.Length;
                                                ticks = fi.LastWriteTimeUtc.Ticks;
                                            }
                                        }
                                        catch { }
                                    }

                                    bool hidden = isHidden || (_frnMap.TryGetValue(parentFrn, out var pe) && pe.IsHidden);
                                    _frnMap[frn] = new FileEntry(name, parentDir, size, ticks, frn, isDir, _driveLetter, hidden);

                                    if (oldDirFullPath is not null &&
                                        !oldDirFullPath.Equals(candidateFullPath, StringComparison.OrdinalIgnoreCase))
                                    {
                                        UpdateDescendantsDirectoryPath(oldDirFullPath, candidateFullPath);
                                    }

                                    anyChange = true;
                                }
                            }
                            else if ((reason & (Win32Native.USN_REASON_CLOSE | Win32Native.USN_REASON_DATA_EXTEND | Win32Native.USN_REASON_DATA_OVERWRITE | Win32Native.USN_REASON_DATA_TRUNCATION)) != 0)
                            {
                                if (_frnMap.TryGetValue(frn, out FileEntry? existing) && !existing.IsDirectory)
                                {
                                    try
                                    {
                                        var fi = new FileInfo(existing.FullPath);
                                        if (fi.Exists)
                                        {
                                            long len = fi.Length;
                                            long ticks = fi.LastWriteTimeUtc.Ticks;
                                            if (existing.Size != len || existing.LastModifiedUtcTicks != ticks)
                                            {
                                                existing.Size = len;
                                                existing.LastModifiedUtcTicks = ticks;
                                                anyChange = true;
                                            }
                                        }
                                    }
                                    catch { }
                                }
                            }
                        }

                        offset += (int)recordLen;
                    }
                }

                _nextUsn = nextUsn;
                if (bytesReturned < bufferSize / 2)
                    break;
            }
        }

        return anyChange;
    }

    private bool RemoveEntryAndDescendants(ulong frn)
    {
        if (!_frnMap.Remove(frn, out FileEntry? removed))
            return false;

        if (removed.IsDirectory)
        {
            string oldDir = removed.FullPath;
            string oldPrefix = oldDir.EndsWith('\\') ? oldDir : oldDir + "\\";
            List<ulong>? childKeys = null;
            foreach (var kvp in _frnMap)
            {
                string dir = kvp.Value.DirectoryPath;
                if (dir.Equals(oldDir, StringComparison.OrdinalIgnoreCase) ||
                    dir.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    childKeys ??= new List<ulong>();
                    childKeys.Add(kvp.Key);
                }
            }
            if (childKeys is not null)
            {
                for (int i = 0; i < childKeys.Count; i++)
                    _frnMap.Remove(childKeys[i]);
            }
        }

        return true;
    }

    private void UpdateDescendantsDirectoryPath(string oldDir, string newDir)
    {
        string oldPrefix = oldDir.EndsWith('\\') ? oldDir : oldDir + "\\";
        string newPrefix = newDir.EndsWith('\\') ? newDir : newDir + "\\";

        foreach (var entry in _frnMap.Values)
        {
            string dir = entry.DirectoryPath;
            if (dir.Equals(oldDir, StringComparison.OrdinalIgnoreCase))
            {
                entry.DirectoryPath = newDir;
            }
            else if (dir.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
            {
                entry.DirectoryPath = string.Concat(newPrefix, dir.Substring(oldPrefix.Length));
            }
        }
    }

    private string? ResolveParentPath(ulong parentFrn, string rootPath)
    {
        if ((parentFrn & 0x0000FFFFFFFFFFFFUL) == 5UL)
            return rootPath;

        if (_frnMap.TryGetValue(parentFrn, out FileEntry? parentEntry))
            return parentEntry.FullPath;

        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _watchTask?.Wait(250); } catch { }
        _cts.Dispose();
    }
}

