using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Bazaq.Models;

namespace Bazaq.Indexing;

internal sealed class DirectoryChangeWatcher : IDisposable
{
    private enum ChangeKind
    {
        Created,
        Deleted,
        Renamed,
        Changed
    }

    private readonly record struct QueuedChange(ChangeKind Kind, string FullPath, string? OldFullPath);

    private const int DebounceMs = 1200;
    private const int SnapshotMinIntervalMs = 2500;
    private const int OverflowRescanCooldownMs = 30_000;

    private readonly char _driveLetter;
    private readonly string _rootPath;
    private readonly string[] _excludedForDrive;
    // Keyed by existing entry.DirectoryPath strings -> zero duplicate FullPath strings in RAM!
    private readonly Dictionary<string, List<FileEntry>> _dirMap;
    private readonly Action<char, FileEntry[]> _onSnapshotChanged;
    private readonly Action<char>? _onOverflowRescan;
    private readonly ConcurrentQueue<QueuedChange> _queue = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly CancellationTokenSource _cts = new();
    private FileSystemWatcher? _fsw;
    private Task? _workerTask;
    private bool _hasUnpublishedStructuralChange;
    private long _lastSnapshotTick;
    private long _lastOverflowRescanTick;
    private volatile bool _disposed;

    public DirectoryChangeWatcher(
        char driveLetter,
        FileEntry[] initialEntries,
        string[] excludedForDrive,
        Action<char, FileEntry[]> onSnapshotChanged,
        Action<char>? onOverflowRescan = null)
    {
        _driveLetter = char.ToUpperInvariant(driveLetter);
        _rootPath = $"{_driveLetter}:\\";
        _excludedForDrive = excludedForDrive ?? Array.Empty<string>();
        _onSnapshotChanged = onSnapshotChanged;
        _onOverflowRescan = onOverflowRescan;

        _dirMap = new Dictionary<string, List<FileEntry>>(
            Math.Max(256, initialEntries.Length / 12),
            StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < initialEntries.Length; i++)
        {
            var e = initialEntries[i];
            if (e.IsRemoved) continue;
            if (!_dirMap.TryGetValue(e.DirectoryPath, out var list))
            {
                list = new List<FileEntry>(4);
                _dirMap[e.DirectoryPath] = list;
            }
            list.Add(e);
        }

        // Trim oversized slack on directory lists once after initial bulk load
        foreach (var list in _dirMap.Values)
            list.TrimExcess();
    }

    public void Start()
    {
        if (_disposed) return;

        try
        {
            var fsw = new FileSystemWatcher(_rootPath)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 256 * 1024,
                // Do NOT watch NotifyFilters.Size at drive root: log/browser/DB writes flood the buffer
                // and trigger endless overflow rescans in Task Manager.
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
            };

            fsw.Created += (_, e) => Enqueue(ChangeKind.Created, e.FullPath, null);
            fsw.Deleted += (_, e) => Enqueue(ChangeKind.Deleted, e.FullPath, null);
            fsw.Renamed += (_, e) => Enqueue(ChangeKind.Renamed, e.FullPath, e.OldFullPath);
            fsw.Error += (_, _) =>
            {
                if (_disposed || _cts.IsCancellationRequested)
                    return;
                long now = Environment.TickCount64;
                long last = Interlocked.Read(ref _lastOverflowRescanTick);
                if (now - last >= OverflowRescanCooldownMs &&
                    Interlocked.CompareExchange(ref _lastOverflowRescanTick, now, last) == last)
                {
                    _onOverflowRescan?.Invoke(_driveLetter);
                }
            };

            _fsw = fsw;
            _lastSnapshotTick = Environment.TickCount64;
            _lastOverflowRescanTick = Environment.TickCount64;
            _workerTask = Task.Run(ProcessLoopAsync);
            fsw.EnableRaisingEvents = true;
        }
        catch
        {
            // Drive may not support FileSystemWatcher
        }
    }

    private void Enqueue(ChangeKind kind, string fullPath, string? oldFullPath)
    {
        if (_disposed || string.IsNullOrEmpty(fullPath)) return;
        _queue.Enqueue(new QueuedChange(kind, fullPath, oldFullPath));
        try { _signal.Set(); } catch { }
    }

    private async Task ProcessLoopAsync()
    {
        var token = _cts.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Run(() => _signal.WaitOne(1000), token).ConfigureAwait(false);
                if (token.IsCancellationRequested) break;
                if (_queue.IsEmpty && !_hasUnpublishedStructuralChange) continue;

                // Debounce so multi-file operations batch cleanly
                if (!_queue.IsEmpty)
                {
                    await Task.Delay(DebounceMs, token).ConfigureAwait(false);
                    if (token.IsCancellationRequested) break;

                    while (_queue.TryDequeue(out var change))
                    {
                        if (token.IsCancellationRequested) break;
                        if (ApplyChange(change))
                            _hasUnpublishedStructuralChange = true;
                    }
                }

                if (_hasUnpublishedStructuralChange &&
                    !token.IsCancellationRequested &&
                    Environment.TickCount64 - _lastSnapshotTick >= SnapshotMinIntervalMs)
                {
                    _hasUnpublishedStructuralChange = false;
                    _lastSnapshotTick = Environment.TickCount64;
                    _onSnapshotChanged(_driveLetter, BuildSnapshot());
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    private FileEntry[] BuildSnapshot()
    {
        int total = 0;
        foreach (var list in _dirMap.Values)
            total += list.Count;

        var arr = new FileEntry[total];
        int idx = 0;
        foreach (var list in _dirMap.Values)
        {
            for (int i = 0; i < list.Count; i++)
                arr[idx++] = list[i];
        }
        return arr;
    }

    private bool ApplyChange(QueuedChange change)
    {
        return change.Kind switch
        {
            ChangeKind.Created => HandleCreated(change.FullPath),
            ChangeKind.Deleted => HandleDeleted(change.FullPath),
            ChangeKind.Renamed => HandleRenamed(change.OldFullPath, change.FullPath),
            ChangeKind.Changed => HandleModified(change.FullPath),
            _ => false
        };
    }

    private static string NormalizeDir(string dirPath)
    {
        if (dirPath.Length > 3 && dirPath.EndsWith("\\"))
            return dirPath.TrimEnd('\\');
        return dirPath;
    }

    private bool TryFindEntry(string fullPath, out string dirPath, out string name, out List<FileEntry>? list, out int index)
    {
        dirPath = NormalizeDir(Path.GetDirectoryName(fullPath) ?? string.Empty);
        name = Path.GetFileName(fullPath);
        list = null;
        index = -1;
        if (string.IsNullOrEmpty(dirPath) || string.IsNullOrEmpty(name))
            return false;
        if (!_dirMap.TryGetValue(dirPath, out list))
            return false;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                return true;
            }
        }
        return false;
    }

    private bool HandleCreated(string fullPath)
    {
        if (IsIgnoredPath(fullPath))
            return false;

        try
        {
            if (Directory.Exists(fullPath))
            {
                bool changed = AddSingleDirectory(fullPath);
                if (EnumerateNewDirectoryContents(fullPath))
                    changed = true;
                return changed;
            }

            if (File.Exists(fullPath))
                return AddOrUpdateFile(fullPath);
        }
        catch
        {
        }

        return false;
    }

    private bool HandleDeleted(string fullPath)
    {
        bool changed = false;
        bool wasDirectory = false;

        if (TryFindEntry(fullPath, out _, out _, out var list, out int idx) && list is not null)
        {
            wasDirectory = list[idx].IsDirectory;
            list.RemoveAt(idx);
            changed = true;
        }

        // Only scan directory subtree keys when the deleted item was actually a known directory
        if (wasDirectory)
        {
            string normDir = NormalizeDir(fullPath);
            string prefix = normDir.EndsWith("\\") ? normDir : normDir + "\\";
            List<string>? keysToRemove = null;

            foreach (string key in _dirMap.Keys)
            {
                if (key.Equals(normDir, StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    keysToRemove ??= new List<string>();
                    keysToRemove.Add(key);
                }
            }

            if (keysToRemove is not null)
            {
                for (int i = 0; i < keysToRemove.Count; i++)
                    _dirMap.Remove(keysToRemove[i]);
                changed = true;
            }
        }

        return changed;
    }

    private bool HandleRenamed(string? oldPath, string newPath)
    {
        if (string.IsNullOrEmpty(oldPath))
            return HandleCreated(newPath);

        if (IsIgnoredPath(newPath))
            return HandleDeleted(oldPath);

        if (!TryFindEntry(oldPath, out _, out _, out var oldList, out int oldIdx) || oldList is null)
            return HandleCreated(newPath);

        FileEntry existing = oldList[oldIdx];
        string newDir = NormalizeDir(Path.GetDirectoryName(newPath) ?? string.Empty);
        string newName = Path.GetFileName(newPath);
        if (string.IsNullOrEmpty(newDir) || string.IsNullOrEmpty(newName))
            return true;

        oldList.RemoveAt(oldIdx);
        existing.Name = newName;
        existing.DirectoryPath = newDir;
        try
        {
            var attrs = File.GetAttributes(newPath);
            existing.IsHidden = (attrs & FileAttributes.Hidden) != 0;
        }
        catch { }

        if (!_dirMap.TryGetValue(newDir, out var destList))
        {
            destList = new List<FileEntry>(4);
            _dirMap[newDir] = destList;
        }
        destList.Add(existing);

        if (existing.IsDirectory)
        {
            string oldDirNorm = NormalizeDir(oldPath);
            string oldPrefix = oldDirNorm.EndsWith("\\") ? oldDirNorm : oldDirNorm + "\\";
            string newDirNorm = NormalizeDir(newPath);
            string newPrefix = newDirNorm.EndsWith("\\") ? newDirNorm : newDirNorm + "\\";

            var movedDirs = new List<(string OldKey, string NewKey, List<FileEntry> Entries)>();
            foreach (var kvp in _dirMap)
            {
                if (kvp.Key.Equals(oldDirNorm, StringComparison.OrdinalIgnoreCase))
                {
                    movedDirs.Add((kvp.Key, newDirNorm, kvp.Value));
                }
                else if (kvp.Key.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    string suffix = kvp.Key.Substring(oldPrefix.Length);
                    movedDirs.Add((kvp.Key, newPrefix + suffix, kvp.Value));
                }
            }

            foreach (var item in movedDirs)
            {
                _dirMap.Remove(item.OldKey);
                for (int i = 0; i < item.Entries.Count; i++)
                    item.Entries[i].DirectoryPath = item.NewKey;
                _dirMap[item.NewKey] = item.Entries;
            }
        }

        return true;
    }

    private bool HandleModified(string fullPath)
    {
        if (IsIgnoredPath(fullPath))
            return false;

        if (!TryFindEntry(fullPath, out _, out _, out var list, out int idx) || list is null)
            return false;

        FileEntry existing = list[idx];
        if (existing.IsDirectory)
            return false;

        try
        {
            var fi = new FileInfo(fullPath);
            if (!fi.Exists)
                return false;

            long ticks = fi.LastWriteTimeUtc.Ticks;
            long len = fi.Length;
            bool hidden = (fi.Attributes & FileAttributes.Hidden) != 0;

            if (existing.Size != len || existing.LastModifiedUtcTicks != ticks || existing.IsHidden != hidden)
            {
                existing.Size = len;
                existing.LastModifiedUtcTicks = ticks;
                existing.IsHidden = hidden;
                return true;
            }
        }
        catch { }

        return false;
    }

    private bool AddSingleDirectory(string dirPath)
    {
        string parent = NormalizeDir(Path.GetDirectoryName(dirPath) ?? string.Empty);
        string name = Path.GetFileName(dirPath);
        if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(name))
            return false;

        if (_dirMap.TryGetValue(parent, out var list))
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
        }
        else
        {
            list = new List<FileEntry>(4);
            _dirMap[parent] = list;
        }

        bool hidden = false;
        long ticks = DateTime.UtcNow.Ticks;
        try
        {
            var di = new DirectoryInfo(dirPath);
            hidden = (di.Attributes & FileAttributes.Hidden) != 0;
            ticks = di.LastWriteTimeUtc.Ticks;
        }
        catch { }

        list.Add(new FileEntry(name, parent, -1, ticks, 0, true, _driveLetter, hidden));
        return true;
    }

    private bool AddOrUpdateFile(string filePath)
    {
        string parent = NormalizeDir(Path.GetDirectoryName(filePath) ?? string.Empty);
        string name = Path.GetFileName(filePath);
        if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(name))
            return false;

        var fi = new FileInfo(filePath);
        if (!fi.Exists) return false;

        bool hidden = (fi.Attributes & FileAttributes.Hidden) != 0;
        long len = fi.Length;
        long ticks = fi.LastWriteTimeUtc.Ticks;

        if (_dirMap.TryGetValue(parent, out var list))
        {
            for (int i = 0; i < list.Count; i++)
            {
                var existing = list[i];
                if (!existing.IsDirectory && existing.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    if (existing.Size == len && existing.LastModifiedUtcTicks == ticks && existing.IsHidden == hidden)
                        return false;
                    existing.Size = len;
                    existing.LastModifiedUtcTicks = ticks;
                    existing.IsHidden = hidden;
                    return true;
                }
            }
        }
        else
        {
            list = new List<FileEntry>(4);
            _dirMap[parent] = list;
        }

        list.Add(new FileEntry(name, parent, len, ticks, 0, false, _driveLetter, hidden));
        return true;
    }

    private bool EnumerateNewDirectoryContents(string rootDir)
    {
        bool any = false;
        var stack = new Stack<string>();
        stack.Push(rootDir);

        while (stack.Count > 0)
        {
            string current = stack.Pop();
            try
            {
                foreach (string subDir in Directory.EnumerateDirectories(current))
                {
                    if (IsIgnoredPath(subDir)) continue;
                    try
                    {
                        var di = new DirectoryInfo(subDir);
                        if ((di.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (AddSingleDirectory(subDir))
                            any = true;
                        stack.Push(subDir);
                    }
                    catch { }
                }
            }
            catch { }

            try
            {
                foreach (string file in Directory.EnumerateFiles(current))
                {
                    if (IsIgnoredPath(file)) continue;
                    try
                    {
                        if (AddOrUpdateFile(file))
                            any = true;
                    }
                    catch { }
                }
            }
            catch { }
        }

        return any;
    }

    private bool IsIgnoredPath(string fullPath)
    {
        if (fullPath.Length <= _rootPath.Length) return true;

        if (fullPath.StartsWith(_rootPath, StringComparison.OrdinalIgnoreCase) &&
            fullPath[_rootPath.Length] == '$')
        {
            return true;
        }

        return NtfsMftScanner.IsPathExcluded(fullPath, _excludedForDrive);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_fsw is not null)
            {
                _fsw.EnableRaisingEvents = false;
                _fsw.Dispose();
            }
        }
        catch { }

        _cts.Cancel();
        try { _signal.Set(); } catch { }
        try { _workerTask?.Wait(250); } catch { }
        _signal.Dispose();
        _cts.Dispose();
    }
}
