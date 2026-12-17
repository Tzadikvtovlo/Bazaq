using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace Bazaq.Models;

public sealed class DriveStatusInfo : INotifyPropertyChanged
{
    private string _volumeLabel = string.Empty;
    private string _fileSystem = string.Empty;
    private DriveType _driveType;
    private bool _isUsbBus;
    private bool _isIndexed;
    private bool _isScanning;
    private bool _isWatching;
    private int _entryCount;
    private string _statusNote = string.Empty;
    private bool _isSelectedFilter;

    public char Letter { get; init; }

    public string VolumeLabel
    {
        get => _volumeLabel;
        set
        {
            if (!string.Equals(_volumeLabel, value, StringComparison.Ordinal))
            {
                _volumeLabel = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayTitle));
                OnPropertyChanged(nameof(ShortLabel));
                OnPropertyChanged(nameof(FullToolTipText));
            }
        }
    }

    public string FileSystem
    {
        get => _fileSystem;
        set
        {
            if (!string.Equals(_fileSystem, value, StringComparison.Ordinal))
            {
                _fileSystem = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FullToolTipText));
            }
        }
    }

    public DriveType DriveType
    {
        get => _driveType;
        set
        {
            if (_driveType != value)
            {
                _driveType = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsRemovable));
                OnPropertyChanged(nameof(SummaryText));
                OnPropertyChanged(nameof(CompactCountText));
                OnPropertyChanged(nameof(FullToolTipText));
            }
        }
    }

    public bool IsUsbBus
    {
        get => _isUsbBus;
        set
        {
            if (_isUsbBus != value)
            {
                _isUsbBus = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsRemovable));
                OnPropertyChanged(nameof(SummaryText));
                OnPropertyChanged(nameof(CompactCountText));
                OnPropertyChanged(nameof(FullToolTipText));
            }
        }
    }

    public bool IsRemovable => DriveType == DriveType.Removable || IsUsbBus;

    public string DriveBadge => $"\u200E{Letter}:\u200E";

    public string ShortLabel => VolumeLabel?.Trim() ?? string.Empty;

    public string DisplayTitle =>
        string.IsNullOrWhiteSpace(VolumeLabel)
            ? $"\u200E{Letter}:\u200E"
            : $"\u200E{Letter}: ({VolumeLabel})\u200E";

    public bool IsIndexed
    {
        get => _isIndexed;
        set
        {
            if (_isIndexed != value)
            {
                _isIndexed = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SummaryText));
                OnPropertyChanged(nameof(CompactCountText));
                OnPropertyChanged(nameof(FullToolTipText));
            }
        }
    }

    public bool IsScanning
    {
        get => _isScanning;
        set
        {
            if (_isScanning != value)
            {
                _isScanning = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SummaryText));
                OnPropertyChanged(nameof(CompactCountText));
                OnPropertyChanged(nameof(FullToolTipText));
            }
        }
    }

    public bool IsWatching
    {
        get => _isWatching;
        set
        {
            if (_isWatching != value)
            {
                _isWatching = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FullToolTipText));
            }
        }
    }

    public int EntryCount
    {
        get => _entryCount;
        set
        {
            if (_entryCount != value)
            {
                _entryCount = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SummaryText));
                OnPropertyChanged(nameof(CompactCountText));
                OnPropertyChanged(nameof(FullToolTipText));
            }
        }
    }

    public string StatusNote
    {
        get => _statusNote;
        set
        {
            if (!string.Equals(_statusNote, value, StringComparison.Ordinal))
            {
                _statusNote = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SummaryText));
                OnPropertyChanged(nameof(CompactCountText));
            }
        }
    }

    public bool IsSelectedFilter
    {
        get => _isSelectedFilter;
        set { if (_isSelectedFilter != value) { _isSelectedFilter = value; OnPropertyChanged(); } }
    }

    public string SummaryText
    {
        get
        {
            if (IsScanning)
                return IsIndexed ? $"{EntryCount:N0} (מעדכן...)" : "סורק...";
            if (!IsIndexed) return IsRemovable ? "לא נסרק" : "ממתין";
            return $"{EntryCount:N0} פריטים";
        }
    }

    public string CompactCountText
    {
        get
        {
            if (IsScanning)
                return IsIndexed ? $"{EntryCount:N0}..." : "סורק...";
            if (!IsIndexed) return IsRemovable ? "לא נסרק" : "ממתין";
            return $"{EntryCount:N0}";
        }
    }

    public string FullToolTipText
    {
        get
        {
            string fsPart = string.IsNullOrWhiteSpace(FileSystem) ? string.Empty : $" [{FileSystem}]";
            string watchPart = IsWatching ? " • מעקב חי פעיל" : string.Empty;
            return $"{DisplayTitle}{fsPart} — {SummaryText}{watchPart}\nלחץ לסינון תוצאות לפי כונן זה";
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

