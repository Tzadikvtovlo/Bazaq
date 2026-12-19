using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Bazaq.Models;
using Bazaq.Search;

namespace Bazaq.Indexing;

public readonly record struct DriveSnapshot(FileEntry[] Entries, bool IsSortedByName);

public sealed class DriveIndexManager : IDisposable
{
    public static readonly Comparison<FileEntry> NameAscComparison =
        static (a, b) => SearchEngine.CompareNamesFast(a.Name, b.Name);

    private readonly AppSettings _settings;
    private readonly ConcurrentDictionary<char, DriveSnapshot> _snapshots = new();
    private readonly ConcurrentDictionary<char, CancellationTokenSource> _activeScans = new();
    private readonly ConcurrentDictionary<char, UsnJournalWatcher> _watchers = new();
    private readonly ConcurrentDictionary<char, DirectoryChangeWatcher> _dirWatchers = new();
    private readonly ConcurrentDictionary<char, bool> _dirtyCaches = new();

    public bool HasDirtyCaches => !_dirtyCaches.IsEmpty;
    private readonly object _drivesLock = new();
    private readonly HashSet<char> _knownLetters = new();
    private readonly HashSet<char> _notifiedArrivalDrives = new();
    private CancellationTokenSource? _topologyCts;

    public ObservableCollection<DriveStatusInfo> Drives { get; } = new();
    public bool IsAdministrator { get; } = CheckIsAdministrator();

    public event Action? IndexUpdated;
    public event Action? MetadataEnriched;
    public event Action<DriveStatusInfo>? RemovableDriveArrived;
    public event Action<string>? StatusMessage;

    public DriveIndexManager(AppSettings settings)
    {
        _settings = settings;
    }

    private static bool CheckIsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static bool CheckIsSortedByName(FileEntry[] entries)
    {
        for (int i = 1; i < entries.Length; i++)
        {
            if (SearchEngine.CompareNamesFast(entries[i - 1].Name, entries[i].Name) > 0)
                return false;
        }
        return true;
    }

    public void RefreshDrivesList()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.Invoke(RefreshDrivesList);
            return;
        }

        var currentDrives = DriveInfo.GetDrives()
            .Where(d => d.IsReady && (d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable))
            .Select(d =>
            {
                char ltr = char.ToUpperInvariant(d.Name[0]);
                bool isUsb = SafeEjectHelper.IsUsbOrRemovableDrive(ltr, d.DriveType);
                return (Info: d, Letter: ltr, IsUsb: isUsb);
            })
            .OrderBy(x => x.IsUsb ? 1 : 0)
            .ThenBy(x => x.Letter)
            .ToList();

        lock (_drivesLock)
        {
            var activeLetters = currentDrives.Select(d => d.Letter).ToHashSet();

            for (int i = Drives.Count - 1; i >= 0; i--)
            {
                if (!activeLetters.Contains(Drives[i].Letter))
                {
                    char removed = Drives[i].Letter;
                    ReleaseDriveResources(removed, removeEntries: true);
                    _knownLetters.Remove(removed);
                    _notifiedArrivalDrives.Remove(removed);
                    Drives.RemoveAt(i);
                }
            }

            foreach (var item in currentDrives)
            {
                string label = string.Empty;
                string fs = string.Empty;
                try { label = item.Info.VolumeLabel; } catch { }
                try { fs = item.Info.DriveFormat; } catch { }

                var existing = Drives.FirstOrDefault(d => d.Letter == item.Letter);
                if (existing is null)
                {
                    Drives.Add(new DriveStatusInfo
                    {
                        Letter = item.Letter,
                        VolumeLabel = label,
                        FileSystem = fs,
                        DriveType = item.Info.DriveType,
                        IsUsbBus = item.IsUsb
                    });
                }
                else
                {
                    if (!string.IsNullOrEmpty(label)) existing.VolumeLabel = label;
                    if (!string.IsNullOrEmpty(fs)) existing.FileSystem = fs;
                    existing.DriveType = item.Info.DriveType;
                    if (item.IsUsb) existing.IsUsbBus = true;
                }
            }
        }
    }

    public async Task StartupIndexAsync()
    {
        RefreshDrivesList();
        lock (_drivesLock)
        {
            foreach (var d in Drives)
                _knownLetters.Add(d.Letter);
        }

        if (_settings.EnableIndexCache)
        {
            var fixedDrives = Drives
                .Where(d => !d.IsRemovable && !_settings.ExcludedFixedDrives.Contains(d.Letter))
                .ToList();

            if (fixedDrives.Count > 0)
            {
                var sw = Stopwatch.StartNew();
                bool anyLoaded = false;

                await Task.Run(() =>
                {
                    foreach (var d in fixedDrives)
                    {
                        string[] excl = Array.Empty<string>();
                        if (IndexCacheManager.TryLoadDrive(d.Letter, excl, _settings.CalculateFolderSizes, out FileEntry[] cached, out _))
                        {
                            if (!CheckIsSortedByName(cached) && cached.Length > 1)
                                Array.Sort(cached, NameAscComparison);
                            _snapshots[d.Letter] = new DriveSnapshot(cached, IsSortedByName: true);
                            d.EntryCount = cached.Length;
                            d.IsIndexed = true;
                            anyLoaded = true;
                        }
                    }
                }).ConfigureAwait(false);

                sw.Stop();
                if (anyLoaded)
                {
                    IndexUpdated?.Invoke();
                    StatusMessage?.Invoke($"נטענו {TotalIndexedCount:N0} פריטים ממטמון תוך {sw.ElapsedMilliseconds:N0} מ\"ש — מסנכרן ברקע...");
                }
            }
        }

        await IndexAllFixedDrivesAsync().ConfigureAwait(false);
    }

    public async Task IndexAllFixedDrivesAsync()
    {
        RefreshDrivesList();
        var targets = Drives
            .Where(d => (!d.IsRemovable && !_settings.ExcludedFixedDrives.Contains(d.Letter)) ||
                        (d.IsRemovable && (d.IsIndexed || _settings.AutoIndexRemovableDrives)))
            .Select(d => d.Letter)
            .ToList();

        var tasks = targets.Select(letter => IndexDriveAsync(letter));
        await Task.WhenAll(tasks).ConfigureAwait(false);

        // Compact transient scan allocations cleanly
        _ = Task.Run(() =>
        {
            try
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: true);
            }
            catch { }
        });
    }

    public async Task IndexDriveAsync(char driveLetter)
    {
        driveLetter = char.ToUpperInvariant(driveLetter);
        DriveStatusInfo? info = Drives.FirstOrDefault(d => d.Letter == driveLetter);
        if (info is null)
        {
            RefreshDrivesList();
            info = Drives.FirstOrDefault(d => d.Letter == driveLetter);
            if (info is null) return;
        }

        ReleaseDriveResources(driveLetter, removeEntries: false);

        var cts = new CancellationTokenSource();
        _activeScans[driveLetter] = cts;

        info.IsScanning = true;
        info.IsWatching = false;
        StatusMessage?.Invoke($"סורק כונן {driveLetter}:...");

        var sw = Stopwatch.StartNew();
        string[] excludedForDrive = Array.Empty<string>();

        try
        {
            bool canTryMft = IsAdministrator &&
                             string.Equals(info.FileSystem, "NTFS", StringComparison.OrdinalIgnoreCase);

            if (canTryMft)
            {
                try
                {
                    MftScanResult mft = await Task.Run(() =>
                    {
                        var res = NtfsMftScanner.ScanDrive(driveLetter, excludedForDrive, cts.Token);
                        if (res.Entries.Length > 1 && !cts.Token.IsCancellationRequested)
                            Array.Sort(res.Entries, NameAscComparison);
                        return res;
                    }, cts.Token).ConfigureAwait(false);

                    _snapshots[driveLetter] = new DriveSnapshot(mft.Entries, IsSortedByName: true);
                    info.EntryCount = mft.Entries.Length;
                    info.IsIndexed = true;
                    info.IsScanning = false;
                    sw.Stop();

                    IndexUpdated?.Invoke();
                    StatusMessage?.Invoke($"כונן {driveLetter}: אונדקס ({mft.Entries.Length:N0} פריטים תוך {sw.ElapsedMilliseconds:N0} מ\"ש)");

                    if (!info.IsRemovable && _settings.WatchFixedNtfsDrives && mft.HasJournal)
                    {
                        var watcher = new UsnJournalWatcher(
                            driveLetter,
                            mft.UsnJournalId,
                            mft.NextUsn,
                            mft.FrnMap,
                            excludedForDrive,
                            OnWatcherSnapshotChanged);
                        _watchers[driveLetter] = watcher;
                        watcher.Start();
                        info.IsWatching = true;
                    }

                    if (!info.IsRemovable && _settings.EnableIndexCache)
                    {
                        _ = Task.Run(() => { if (IndexCacheManager.SaveDrive(driveLetter, mft.Entries, excludedForDrive, _settings.CalculateFolderSizes)) _dirtyCaches.TryRemove(driveLetter, out _); });
                    }

                    _ = NtfsMftScanner.EnrichMetadataAsync(
                        driveLetter,
                        mft.Entries,
                        excludedForDrive,
                        _settings.CalculateFolderSizes,
                        cts.Token,
                        () =>
                        {
                            MetadataEnriched?.Invoke();
                            if (!info.IsRemovable && _settings.EnableIndexCache && !cts.IsCancellationRequested)
                            {
                                if (IndexCacheManager.SaveDrive(driveLetter, mft.Entries, excludedForDrive, _settings.CalculateFolderSizes)) _dirtyCaches.TryRemove(driveLetter, out _);
                            }
                        });

                    return;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch { }
            }

            FileEntry[] entries = await Task.Run(() =>
            {
                var arr = FastDirectoryScanner.ScanDrive(
                    driveLetter,
                    info.IsRemovable,
                    excludedForDrive,
                    _settings.CalculateFolderSizes,
                    cts.Token);
                if (arr.Length > 1 && !cts.Token.IsCancellationRequested)
                    Array.Sort(arr, NameAscComparison);
                return arr;
            }, cts.Token).ConfigureAwait(false);

            _snapshots[driveLetter] = new DriveSnapshot(entries, IsSortedByName: true);
            info.EntryCount = entries.Length;
            info.IsIndexed = true;
            info.IsScanning = false;
            sw.Stop();

            if (!info.IsRemovable && _settings.WatchFixedNtfsDrives)
            {
                var dirWatcher = new DirectoryChangeWatcher(
                    driveLetter,
                    entries,
                    excludedForDrive,
                    OnWatcherSnapshotChanged,
                    ltr => _ = IndexDriveAsync(ltr));
                _dirWatchers[driveLetter] = dirWatcher;
                dirWatcher.Start();
                info.IsWatching = true;
            }

            IndexUpdated?.Invoke();
            StatusMessage?.Invoke($"כונן {driveLetter}: נסרק ({entries.Length:N0} פריטים תוך {sw.ElapsedMilliseconds:N0} מ\"ש) — מוכן לחיפוש ולניתוק בטוח");

            if (!info.IsRemovable && _settings.EnableIndexCache)
            {
                _ = Task.Run(() => { if (IndexCacheManager.SaveDrive(driveLetter, entries, excludedForDrive, _settings.CalculateFolderSizes)) _dirtyCaches.TryRemove(driveLetter, out _); });
            }
        }
        catch (OperationCanceledException)
        {
            info.IsScanning = false;
        }
        catch (Exception ex)
        {
            info.IsScanning = false;
            StatusMessage?.Invoke($"שגיאה בסריקת כונן {driveLetter}:: {ex.Message}");
        }
    }

    public void HandleDeviceArrival(char driveLetter)
    {
        _ = HandleDeviceArrivalAsync(char.ToUpperInvariant(driveLetter));
    }

    public void HandleTopologyChanged()
    {
        CancellationTokenSource cts;
        lock (_drivesLock)
        {
            _topologyCts?.Cancel();
            _topologyCts?.Dispose();
            _topologyCts = new CancellationTokenSource();
            cts = _topologyCts;
        }
        _ = CheckTopologyChangedAsync(cts.Token);
    }

    private async Task CheckTopologyChangedAsync(CancellationToken ct)
    {
        int[] delays = [500, 1500, 3000];
        foreach (int delay in delays)
        {
            try
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            RefreshDrivesList();
            List<DriveStatusInfo> newlyAdded;
            lock (_drivesLock)
            {
                newlyAdded = Drives
                    .Where(d => d.IsRemovable && !_knownLetters.Contains(d.Letter) && !_notifiedArrivalDrives.Contains(d.Letter))
                    .ToList();
                foreach (var d in Drives)
                    _knownLetters.Add(d.Letter);
            }

            foreach (var drv in newlyAdded)
                NotifyOrAutoIndexRemovable(drv);
        }
    }

    private async Task HandleDeviceArrivalAsync(char driveLetter)
    {
        DriveStatusInfo? info = null;
        int nonRemovableChecks = 0;
        for (int attempt = 0; attempt < 20; attempt++)
        {
            RefreshDrivesList();
            info = Drives.FirstOrDefault(d => d.Letter == driveLetter);
            if (info is not null)
            {
                if (info.IsRemovable)
                    break;
                nonRemovableChecks++;
                if (nonRemovableChecks >= 6)
                    break;
            }
            await Task.Delay(500).ConfigureAwait(false);
        }

        lock (_drivesLock)
        {
            if (info is not null)
                _knownLetters.Add(info.Letter);
        }

        if (info is null || !info.IsRemovable) return;
        NotifyOrAutoIndexRemovable(info);
    }

    private void NotifyOrAutoIndexRemovable(DriveStatusInfo info)
    {
        lock (_drivesLock)
        {
            _knownLetters.Add(info.Letter);
            if (!_notifiedArrivalDrives.Add(info.Letter))
                return;
        }

        if (_settings.AutoIndexRemovableDrives)
            _ = IndexDriveAsync(info.Letter);
        else
            RemovableDriveArrived?.Invoke(info);
    }

    public void HandleDeviceQueryRemove(char driveLetter)
    {
        driveLetter = char.ToUpperInvariant(driveLetter);
        lock (_drivesLock)
        {
            _knownLetters.Remove(driveLetter);
            _notifiedArrivalDrives.Remove(driveLetter);
        }
        ReleaseDriveResources(driveLetter, removeEntries: true);
        IndexUpdated?.Invoke();
    }

    public void HandleDeviceRemoveComplete(char driveLetter)
    {
        driveLetter = char.ToUpperInvariant(driveLetter);
        lock (_drivesLock)
        {
            _knownLetters.Remove(driveLetter);
            _notifiedArrivalDrives.Remove(driveLetter);
        }
        ReleaseDriveResources(driveLetter, removeEntries: true);
        RefreshDrivesList();
        IndexUpdated?.Invoke();
    }

    public (bool Success, string Message) EjectRemovableDrive(char driveLetter)
    {
        driveLetter = char.ToUpperInvariant(driveLetter);
        var res = SafeEjectHelper.EjectDrive(driveLetter, ltr =>
        {
            ReleaseDriveResources(ltr, removeEntries: true);
        });

        RefreshDrivesList();
        IndexUpdated?.Invoke();
        StatusMessage?.Invoke(res.Message);
        return res;
    }

    public void ReleaseDriveResources(char driveLetter, bool removeEntries)
    {
        driveLetter = char.ToUpperInvariant(driveLetter);

        if (_activeScans.TryRemove(driveLetter, out var cts))
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }

        if (_watchers.TryRemove(driveLetter, out var watcher))
            watcher.Dispose();
        if (_dirWatchers.TryRemove(driveLetter, out var dirWatcher))
            dirWatcher.Dispose();

        if (removeEntries)
        {
            _snapshots.TryRemove(driveLetter, out _);
            _dirtyCaches.TryRemove(driveLetter, out _);
            if (Drives.FirstOrDefault(d => d.Letter == driveLetter) is { } info)
            {
                info.IsIndexed = false;
                info.IsScanning = false;
                info.IsWatching = false;
                info.EntryCount = 0;
            }
        }
    }

    public int TotalIndexedCount
    {
        get
        {
            int total = 0;
            foreach (var snap in _snapshots.Values)
                total += snap.Entries.Length;
            return total;
        }
    }

    public IEnumerable<KeyValuePair<char, DriveSnapshot>> GetSnapshots() => _snapshots;

    public void SaveAllCaches(bool onlyDirty = true)
    {
        if (!_settings.EnableIndexCache)
            return;

        var targets = Drives
            .Where(x => !x.IsRemovable && x.IsIndexed && (!onlyDirty || _dirtyCaches.ContainsKey(x.Letter)))
            .ToList();
        if (targets.Count == 0)
            return;

        Parallel.ForEach(targets, d =>
        {
            if (_snapshots.TryGetValue(d.Letter, out var snap) && snap.Entries.Length > 0)
            {
                if (IndexCacheManager.SaveDrive(d.Letter, snap.Entries, Array.Empty<string>(), _settings.CalculateFolderSizes))
                    _dirtyCaches.TryRemove(d.Letter, out _);
            }
        });
    }

    public void Dispose()
    {
        try { _topologyCts?.Cancel(); } catch { }
        _topologyCts?.Dispose();
        _topologyCts = null;

        foreach (char ltr in _activeScans.Keys.ToList())
        {
            if (_activeScans.TryRemove(ltr, out var cts))
            {
                try { cts.Cancel(); } catch { }
                cts.Dispose();
            }
        }

        var watchers = new List<IDisposable>();
        foreach (char ltr in _watchers.Keys.ToList())
        {
            if (_watchers.TryRemove(ltr, out var w))
                watchers.Add(w);
        }
        foreach (char ltr in _dirWatchers.Keys.ToList())
        {
            if (_dirWatchers.TryRemove(ltr, out var dw))
                watchers.Add(dw);
        }

        if (watchers.Count > 0)
        {
            Parallel.ForEach(watchers, w =>
            {
                try { w.Dispose(); } catch { }
            });
        }
    }

    public void SetWatchersEnabled(bool enabled)
    {
        if (!enabled)
        {
            foreach (char ltr in _watchers.Keys.ToList())
            {
                if (_watchers.TryRemove(ltr, out var w)) w.Dispose();
                if (Drives.FirstOrDefault(x => x.Letter == ltr) is { } dInfo) dInfo.IsWatching = false;
            }
            foreach (char ltr in _dirWatchers.Keys.ToList())
            {
                if (_dirWatchers.TryRemove(ltr, out var dw)) dw.Dispose();
                if (Drives.FirstOrDefault(x => x.Letter == ltr) is { } dInfo) dInfo.IsWatching = false;
            }
            return;
        }

        foreach (var d in Drives.Where(x => !x.IsRemovable && x.IsIndexed && !x.IsWatching && !_settings.ExcludedFixedDrives.Contains(x.Letter)).ToList())
        {
            if (IsAdministrator && string.Equals(d.FileSystem, "NTFS", StringComparison.OrdinalIgnoreCase))
            {
                _ = IndexDriveAsync(d.Letter);
            }
            else if (_snapshots.TryGetValue(d.Letter, out var snap))
            {
                string[] excl = Array.Empty<string>();
                var dw = new DirectoryChangeWatcher(d.Letter, snap.Entries, excl, OnWatcherSnapshotChanged, ltr => _ = IndexDriveAsync(ltr));
                if (_dirWatchers.TryAdd(d.Letter, dw))
                {
                    dw.Start();
                    d.IsWatching = true;
                }
                else
                {
                    dw.Dispose();
                }
            }
        }
    }

    private void OnWatcherSnapshotChanged(char ltr, FileEntry[] updatedSnapshot)
    {
        _snapshots[ltr] = new DriveSnapshot(updatedSnapshot, IsSortedByName: false);
        _dirtyCaches[ltr] = true;
        if (Drives.FirstOrDefault(x => x.Letter == ltr) is { } dInfo)
            dInfo.EntryCount = updatedSnapshot.Length;
        IndexUpdated?.Invoke();
    }
}
