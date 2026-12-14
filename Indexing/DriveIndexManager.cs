using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Bazaq.Models;

namespace Bazaq.Indexing;

public sealed class DriveIndexManager : IDisposable
{
    private readonly AppSettings _settings;
    private readonly ConcurrentDictionary<char, FileEntry[]> _snapshots = new();
    private readonly ConcurrentDictionary<char, CancellationTokenSource> _activeScans = new();
    private readonly ConcurrentDictionary<char, UsnJournalWatcher> _watchers = new();
    private readonly object _drivesLock = new();

    public ObservableCollection<DriveStatusInfo> Drives { get; } = new();
    public bool IsAdministrator { get; } = CheckIsAdministrator();

    public event Action? IndexUpdated;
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

    public void RefreshDrivesList()
    {
        var currentDrives = DriveInfo.GetDrives()
            .Where(d => d.IsReady && (d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable))
            .OrderBy(d => d.DriveType == DriveType.Removable ? 1 : 0)
            .ThenBy(d => d.Name)
            .ToList();

        lock (_drivesLock)
        {
            var existingLetters = Drives.Select(d => d.Letter).ToHashSet();
            var activeLetters = currentDrives.Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();

            // Remove vanished drives
            for (int i = Drives.Count - 1; i >= 0; i--)
            {
                if (!activeLetters.Contains(Drives[i].Letter))
                {
                    ReleaseDriveResources(Drives[i].Letter, removeEntries: true);
                    Drives.RemoveAt(i);
                }
            }

            foreach (var di in currentDrives)
            {
                char letter = char.ToUpperInvariant(di.Name[0]);
                if (!existingLetters.Contains(letter))
                {
                    string label = string.Empty;
                    string fs = string.Empty;
                    try { label = di.VolumeLabel; } catch { }
                    try { fs = di.DriveFormat; } catch { }

                    Drives.Add(new DriveStatusInfo
                    {
                        Letter = letter,
                        VolumeLabel = label,
                        FileSystem = fs,
                        DriveType = di.DriveType
                    });
                }
            }
        }
    }

    public async Task IndexAllFixedDrivesAsync()
    {
        RefreshDrivesList();
        var targets = Drives
            .Where(d => !d.IsRemovable && !_settings.ExcludedFixedDrives.Contains(d.Letter))
            .Select(d => d.Letter)
            .ToList();

        var tasks = targets.Select(letter => IndexDriveAsync(letter));
        await Task.WhenAll(tasks).ConfigureAwait(false);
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

        // Cancel any previous scan or watcher on this drive cleanly
        ReleaseDriveResources(driveLetter, removeEntries: false);

        var cts = new CancellationTokenSource();
        _activeScans[driveLetter] = cts;

        info.IsScanning = true;
        info.IsWatching = false;
        StatusMessage?.Invoke($"סורק כונן {driveLetter}:...");

        var sw = Stopwatch.StartNew();

        try
        {
            bool canTryMft = IsAdministrator &&
                             string.Equals(info.FileSystem, "NTFS", StringComparison.OrdinalIgnoreCase);

            if (canTryMft)
            {
                try
                {
                    MftScanResult mft = await Task.Run(() => NtfsMftScanner.ScanDrive(driveLetter, cts.Token), cts.Token)
                        .ConfigureAwait(false);

                    _snapshots[driveLetter] = mft.Entries;
                    info.EntryCount = mft.Entries.Length;
                    info.IsIndexed = true;
                    info.IsScanning = false;
                    sw.Stop();

                    IndexUpdated?.Invoke();
                    StatusMessage?.Invoke($"כונן {driveLetter}: אונדקס ({mft.Entries.Length:N0} פריטים תוך {sw.ElapsedMilliseconds:N0} מ\"ש)");

                    // IMPORTANT: Never keep an open USN watcher handle on removable drives!
                    if (!info.IsRemovable && _settings.WatchFixedNtfsDrives && mft.HasJournal)
                    {
                        var watcher = new UsnJournalWatcher(
                            driveLetter,
                            mft.UsnJournalId,
                            mft.NextUsn,
                            mft.FrnMap,
                            (ltr, updatedSnapshot) =>
                            {
                                _snapshots[ltr] = updatedSnapshot;
                                if (Drives.FirstOrDefault(x => x.Letter == ltr) is { } dInfo)
                                    dInfo.EntryCount = updatedSnapshot.Length;
                                IndexUpdated?.Invoke();
                            });
                        _watchers[driveLetter] = watcher;
                        watcher.Start();
                        info.IsWatching = true;
                    }

                    // Background metadata enrichment (size & modified date) without blocking UI/search
                    _ = NtfsMftScanner.EnrichMetadataAsync(
                        driveLetter,
                        mft.Entries,
                        _settings.CalculateFolderSizes,
                        cts.Token,
                        () => IndexUpdated?.Invoke());

                    return;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch
                {
                    // Fall through to parallel directory scan if MFT cannot be opened
                }
            }

            // Fast FindFirstFileExW scanner (removable USB drives, FAT32/exFAT, or non-admin fallback)
            FileEntry[] entries = await Task.Run(
                () => FastDirectoryScanner.ScanDrive(
                    driveLetter,
                    info.IsRemovable,
                    _settings.CalculateFolderSizes,
                    cts.Token),
                cts.Token).ConfigureAwait(false);

            _snapshots[driveLetter] = entries;
            info.EntryCount = entries.Length;
            info.IsIndexed = true;
            info.IsScanning = false;
            sw.Stop();

            IndexUpdated?.Invoke();
            StatusMessage?.Invoke($"כונן {driveLetter}: נסרק ({entries.Length:N0} פריטים תוך {sw.ElapsedMilliseconds:N0} מ\"ש) — מוכן לחיפוש ולניתוק בטוח");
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
        driveLetter = char.ToUpperInvariant(driveLetter);
        RefreshDrivesList();
        DriveStatusInfo? info = Drives.FirstOrDefault(d => d.Letter == driveLetter);
        if (info is null || !info.IsRemovable) return;

        if (_settings.AutoIndexRemovableDrives)
        {
            _ = IndexDriveAsync(driveLetter);
        }
        else
        {
            RemovableDriveArrived?.Invoke(info);
        }
    }

    public void HandleDeviceQueryRemove(char driveLetter)
    {
        // Synchronously release any active scan or watcher on this drive immediately
        // so Windows "Safely Remove Hardware" is never vetoed!
        ReleaseDriveResources(char.ToUpperInvariant(driveLetter), removeEntries: true);
        IndexUpdated?.Invoke();
    }

    public void HandleDeviceRemoveComplete(char driveLetter)
    {
        driveLetter = char.ToUpperInvariant(driveLetter);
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
        {
            watcher.Dispose();
        }

        if (removeEntries)
        {
            _snapshots.TryRemove(driveLetter, out _);
            if (Drives.FirstOrDefault(d => d.Letter == driveLetter) is { } info)
            {
                info.IsIndexed = false;
                info.IsScanning = false;
                info.IsWatching = false;
                info.EntryCount = 0;
            }
        }
    }

    public void RecomputeFolderSizesIfEnabled()
    {
        if (!_settings.CalculateFolderSizes) return;
        Task.Run(() =>
        {
            foreach (var snap in _snapshots.Values)
            {
                NtfsMftScanner.ComputeFolderSizes(snap);
            }
            IndexUpdated?.Invoke();
        });
    }

    public int TotalIndexedCount
    {
        get
        {
            int total = 0;
            foreach (var arr in _snapshots.Values)
                total += arr.Length;
            return total;
        }
    }

    public IEnumerable<KeyValuePair<char, FileEntry[]>> GetSnapshots() => _snapshots;

    public void Dispose()
    {
        foreach (char ltr in _activeScans.Keys.ToList())
            ReleaseDriveResources(ltr, removeEntries: false);
        foreach (char ltr in _watchers.Keys.ToList())
            ReleaseDriveResources(ltr, removeEntries: false);
    }
}
