using System;
using System.IO;

namespace Bazaq.Models;

public sealed class FileEntry
{
    public string Name { get; set; }
    public string DirectoryPath { get; set; }
    public long Size { get; set; } // -1 = directory (uncomputed), -2 = pending metadata
    public long LastModifiedUtcTicks { get; set; } // 0 = unknown/pending
    public ulong Frn { get; set; }
    public bool IsDirectory { get; }
    public char DriveLetter { get; }

    public FileEntry(
        string name,
        string directoryPath,
        long size,
        long lastModifiedUtcTicks,
        ulong frn,
        bool isDirectory,
        char driveLetter)
    {
        Name = name;
        DirectoryPath = directoryPath;
        Size = size;
        LastModifiedUtcTicks = lastModifiedUtcTicks;
        Frn = frn;
        IsDirectory = isDirectory;
        DriveLetter = driveLetter;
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
