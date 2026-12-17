using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    private readonly char _driveLetter;
    private readonly string _rootPath;
    private readonly string[] _excludedForDrive;
    private readonly Dictionary<string, FileEntry> _pathMap;
    private readonly Action<char, FileEntry[]> _onSnapshotChanged;
    private readonly Action<char>? _onOverflowRescan;
    private readonly ConcurrentQueue<QueuedChange> _queue = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly CancellationTokenSource _cts = new();
    private FileSystemWatcher? _fsw;
    private Task? _workerTask;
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

        _pathMap = new Dictionary<string, FileEntry>(initialEntries.Length + 256, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < initialEntries.Length; i++)
        {
            var e = initialEntries[i];
            _pathMap[e.FullPath] = e;
        }
    }

    public void Start()
    {
        if (_disposed) return;

        try
        {
            var fsw = new FileSystemWatcher(_rootPath)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName |
                               NotifyFilters.DirectoryName |
                               NotifyFilters.LastWrite |
                               NotifyFilters.Size |
                               NotifyFilters.Attributes
            };

            fsw.Created += (_, e) => Enqueue(ChangeKind.Created, e.FullPath, null);
            fsw.Deleted += (_, e) => Enqueue(ChangeKind.Deleted, e.FullPath, null);
            fsw.Renamed += (_, e) => Enqueue(ChangeKind.Renamed, e.FullPath, e.OldFullPath);
            fsw.Changed += (_, e) => Enqueue(ChangeKind.Changed, e.FullPath, null);
            fsw.Error += (_, _) =>
            {
                if (!_disposed && !_cts.IsCancellationRequested)
                    _onOverflowRescan?.Invoke(_driveLetter);
            };

            _fsw = fsw;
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
                if (_queue.IsEmpty) continue;

                // Short debounce so multi-file operations batch cleanly
                await Task.Delay(180, token).ConfigureAwait(false);
                if (token.IsCancellationRequested) break;

                bool anyChange = false;
                while (_queue.TryDequeue(out var change))
                {
                    if (ApplyChange(change))
                        anyChange = true;
                }

                if (anyChange)
                {
                    FileEntry[] snapshot;
                    lock (_pathMap)
                    {
                        snapshot = _pathMap.Values.ToArray();
                    }
                    _onSnapshotChanged(_driveLetter, snapshot);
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

    private bool ApplyChange(QueuedChange change)
    {
        lock (_pathMap)
        {
            switch (change.Kind)
            {
                case ChangeKind.Created:
                    return HandleCreated(change.FullPath);

                case ChangeKind.Deleted:
                    return HandleDeleted(change.FullPath);

                case ChangeKind.Renamed:
                    return HandleRenamed(change.OldFullPath, change.FullPath);

                case ChangeKind.Changed:
                    return HandleModified(change.FullPath);

                default:
                    return false;
            }
        }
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
                // If a folder was moved in or restored from Recycle Bin, index its existing contents too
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
        bool changed = _pathMap.Remove(fullPath, out var removed);
        string prefix = fullPath.EndsWith('\\') ? fullPath : fullPath + "\\";

        if (removed?.IsDirectory == true || !changed)
        {
            List<string>? toRemove = null;
            foreach (string key in _pathMap.Keys)
            {
                if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    toRemove ??= new List<string>();
                    toRemove.Add(key);
                }
            }
            if (toRemove is not null)
            {
                for (int i = 0; i < toRemove.Count; i++)
                    _pathMap.Remove(toRemove[i]);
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

        if (!_pathMap.TryGetValue(oldPath, out var existing))
            return HandleCreated(newPath);

        _pathMap.Remove(oldPath);

        string? newDir = Path.GetDirectoryName(newPath);
        string newName = Path.GetFileName(newPath);
        if (string.IsNullOrEmpty(newDir) || string.IsNullOrEmpty(newName))
            return true;

        existing.Name = newName;
        existing.DirectoryPath = newDir;
        try
        {
            var attrs = File.GetAttributes(newPath);
            existing.IsHidden = (attrs & FileAttributes.Hidden) != 0;
        }
        catch { }

        _pathMap[newPath] = existing;

        if (existing.IsDirectory)
        {
            string oldPrefix = oldPath.EndsWith('\\') ? oldPath : oldPath + "\\";
            string newPrefix = newPath.EndsWith('\\') ? newPath : newPath + "\\";

            var descendants = new List<(string OldKey, string NewKey, FileEntry Entry)>();
            foreach (var kvp in _pathMap)
            {
                if (kvp.Key.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    string suffix = kvp.Key.Substring(oldPrefix.Length);
                    descendants.Add((kvp.Key, newPrefix + suffix, kvp.Value));
                }
            }

            foreach (var item in descendants)
            {
                _pathMap.Remove(item.OldKey);
                if (item.Entry.DirectoryPath.Equals(oldPath, StringComparison.OrdinalIgnoreCase))
                {
                    item.Entry.DirectoryPath = newPath;
                }
                else if (item.Entry.DirectoryPath.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    item.Entry.DirectoryPath = newPrefix + item.Entry.DirectoryPath.Substring(oldPrefix.Length);
                }
                _pathMap[item.NewKey] = item.Entry;
            }
        }

        return true;
    }

    private bool HandleModified(string fullPath)
    {
        if (IsIgnoredPath(fullPath))
            return false;

        if (!_pathMap.TryGetValue(fullPath, out var existing) || existing.IsDirectory)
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
        string? parent = Path.GetDirectoryName(dirPath);
        string name = Path.GetFileName(dirPath);
        if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(name))
            return false;

        bool hidden = false;
        long ticks = DateTime.UtcNow.Ticks;
        try
        {
            var di = new DirectoryInfo(dirPath);
            hidden = (di.Attributes & FileAttributes.Hidden) != 0;
            ticks = di.LastWriteTimeUtc.Ticks;
        }
        catch { }

        if (_pathMap.ContainsKey(dirPath))
            return false;

        _pathMap[dirPath] = new FileEntry(name, parent, -1, ticks, 0, true, _driveLetter, hidden);
        return true;
    }

    private bool AddOrUpdateFile(string filePath)
    {
        string? parent = Path.GetDirectoryName(filePath);
        string name = Path.GetFileName(filePath);
        if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(name))
            return false;

        var fi = new FileInfo(filePath);
        if (!fi.Exists) return false;

        bool hidden = (fi.Attributes & FileAttributes.Hidden) != 0;
        long len = fi.Length;
        long ticks = fi.LastWriteTimeUtc.Ticks;

        if (_pathMap.TryGetValue(filePath, out var existing) && !existing.IsDirectory)
        {
            if (existing.Size == len && existing.LastModifiedUtcTicks == ticks && existing.IsHidden == hidden)
                return false;
            existing.Size = len;
            existing.LastModifiedUtcTicks = ticks;
            existing.IsHidden = hidden;
            return true;
        }

        _pathMap[filePath] = new FileEntry(name, parent, len, ticks, 0, false, _driveLetter, hidden);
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
        // Skip root system $-folders such as $Recycle.Bin, $SysReset, etc.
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

