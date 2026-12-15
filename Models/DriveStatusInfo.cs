using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace Bazaq.Models;

public sealed class DriveStatusInfo : INotifyPropertyChanged
{
    private bool _isIndexed;
    private bool _isScanning;
    private bool _isWatching;
    private int _entryCount;
    private string _statusNote = string.Empty;
    private bool _isSelectedFilter;

    public char Letter { get; init; }
    public string VolumeLabel { get; set; } = string.Empty;
    public string FileSystem { get; set; } = string.Empty;
    public DriveType DriveType { get; set; }
    public bool IsUsbBus { get; set; }
    public bool IsRemovable => DriveType == DriveType.Removable || IsUsbBus;

    public string DisplayTitle =>
        string.IsNullOrWhiteSpace(VolumeLabel)
            ? $"{Letter}:"
            : $"{Letter}: ({VolumeLabel})";

    public bool IsIndexed
    {
        get => _isIndexed;
        set { if (_isIndexed != value) { _isIndexed = value; OnPropertyChanged(); OnPropertyChanged(nameof(SummaryText)); } }
    }

    public bool IsScanning
    {
        get => _isScanning;
        set { if (_isScanning != value) { _isScanning = value; OnPropertyChanged(); OnPropertyChanged(nameof(SummaryText)); } }
    }

    public bool IsWatching
    {
        get => _isWatching;
        set { if (_isWatching != value) { _isWatching = value; OnPropertyChanged(); OnPropertyChanged(nameof(SummaryText)); } }
    }

    public int EntryCount
    {
        get => _entryCount;
        set { if (_entryCount != value) { _entryCount = value; OnPropertyChanged(); OnPropertyChanged(nameof(SummaryText)); } }
    }

    public string StatusNote
    {
        get => _statusNote;
        set { if (_statusNote != value) { _statusNote = value; OnPropertyChanged(); OnPropertyChanged(nameof(SummaryText)); } }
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

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
