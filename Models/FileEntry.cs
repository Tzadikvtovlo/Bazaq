using System;

namespace Bazaq.Models;

public sealed class FileEntry
{
    private byte _flags; // bit 0: IsDirectory, bit 1: IsHidden, bit 2: IsRemoved

    public string Name { get; set; }
    public string DirectoryPath { get; set; }
    public long Size { get; set; } // -1 = directory (uncomputed), -2 = pending metadata
    public long LastModifiedUtcTicks { get; set; } // 0 = unknown/pending
    public ulong Frn { get; set; }
    public char DriveLetter { get; }

    public bool IsDirectory => (_flags & 1) != 0;

    public bool IsHidden
    {
        get => (_flags & 2) != 0;
        set { if (value) _flags |= 2; else _flags = (byte)(_flags & ~2); }
    }

    public bool IsRemoved
    {
        get => (_flags & 4) != 0;
        set { if (value) _flags |= 4; else _flags = (byte)(_flags & ~4); }
    }

    public FileEntry(
        string name,
        string directoryPath,
        long size,
        long lastModifiedUtcTicks,
        ulong frn,
        bool isDirectory,
        char driveLetter,
        bool isHidden = false)
    {
        Name = name;
        DirectoryPath = directoryPath;
        Size = size;
        LastModifiedUtcTicks = lastModifiedUtcTicks;
        Frn = frn;
        DriveLetter = driveLetter;
        if (isDirectory) _flags |= 1;
        if (isHidden) _flags |= 2;
    }

    public string FullPath =>
        DirectoryPath.EndsWith('\\')
            ? string.Concat(DirectoryPath, Name)
            : string.Concat(DirectoryPath, "\\", Name);

    public ReadOnlySpan<char> ExtensionSpan
    {
        get
        {
            if (IsDirectory) return ReadOnlySpan<char>.Empty;
            int idx = Name.LastIndexOf('.');
            if (idx <= 0 || idx == Name.Length - 1) return ReadOnlySpan<char>.Empty;
            return Name.AsSpan(idx);
        }
    }

    public string ExtensionDisplay
    {
        get
        {
            if (IsDirectory) return "תיקייה";
            int idx = Name.LastIndexOf('.');
            if (idx <= 0 || idx == Name.Length - 1) return "קובץ";
            return Name.Substring(idx + 1).ToUpperInvariant();
        }
    }

    public string SizeDisplay
    {
        get
        {
            if (Size == -2) return "...";
            if (Size < 0) return IsDirectory ? "—" : "";
            return FormatSize(Size);
        }
    }

    public string DateDisplay
    {
        get
        {
            if (LastModifiedUtcTicks <= 0) return "";
            var local = new DateTime(LastModifiedUtcTicks, DateTimeKind.Utc).ToLocalTime();
            return local.ToString("dd/MM/yyyy HH:mm");
        }
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 0) return "—";
        if (bytes < 1024) return $"{bytes:N0} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:N1} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:N1} MB";
        double gb = mb / 1024.0;
        return $"{gb:N2} GB";
    }
}
