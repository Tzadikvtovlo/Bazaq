using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Bazaq.Models;

namespace Bazaq.Indexing;

public static class IndexCacheManager
{
    private const uint Magic = 0x31435A42; // "BZC1"
    private const int FormatVersion = 1;
    private static readonly ConcurrentDictionary<char, object> DriveLocks = new();

    public static string CacheDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Bazaq", "cache");

    private static string GetCachePath(char driveLetter) =>
        Path.Combine(CacheDirectory, $"drive_{char.ToUpperInvariant(driveLetter)}.bzc");

    private static ulong ComputeConfigHash(string[] excludedForDrive, bool calculateFolderSizes)
    {
        ulong hash = 14695981039346656037UL;
        void Mix(string s)
        {
            foreach (char ch in s)
            {
                hash ^= char.ToLowerInvariant(ch);
                hash *= 1099511628211UL;
            }
            hash ^= 0xFF;
            hash *= 1099511628211UL;
        }

        Mix(calculateFolderSizes ? "1" : "0");
        foreach (string item in excludedForDrive.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            Mix(item);

        return hash;
    }

    public static bool SaveDrive(char driveLetter, FileEntry[] entries, string[] excludedForDrive, bool calculateFolderSizes)
    {
        driveLetter = char.ToUpperInvariant(driveLetter);
        object gate = DriveLocks.GetOrAdd(driveLetter, _ => new object());

        lock (gate)
        {
            string targetPath = GetCachePath(driveLetter);
            string tmpPath = targetPath + ".tmp";

            try
            {
                Directory.CreateDirectory(CacheDirectory);

                // Deduplicate DirectoryPath strings across all live entries
                var dirMap = new Dictionary<string, int>(Math.Max(256, entries.Length / 12), StringComparer.Ordinal);
                var dirList = new List<string>(Math.Max(256, entries.Length / 12));
                int liveCount = 0;

                for (int i = 0; i < entries.Length; i++)
                {
                    FileEntry e = entries[i];
                    if (e.IsRemoved) continue;
                    liveCount++;
                    if (!dirMap.ContainsKey(e.DirectoryPath))
                    {
                        dirMap[e.DirectoryPath] = dirList.Count;
                        dirList.Add(e.DirectoryPath);
                    }
                }

                ulong cfgHash = ComputeConfigHash(excludedForDrive, calculateFolderSizes);

                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                using (var gz = new GZipStream(fs, CompressionLevel.Fastest, leaveOpen: true))
                using (var bs = new BufferedStream(gz, 65536))
                using (var bw = new BinaryWriter(bs, Encoding.UTF8, leaveOpen: false))
                {
                    bw.Write(Magic);
                    bw.Write(FormatVersion);
                    bw.Write(DateTime.UtcNow.Ticks);
                    bw.Write(cfgHash);
                    bw.Write(dirList.Count);
                    bw.Write(liveCount);

                    for (int i = 0; i < dirList.Count; i++)
                        bw.Write(dirList[i]);

                    for (int i = 0; i < entries.Length; i++)
                    {
                        FileEntry e = entries[i];
                        if (e.IsRemoved) continue;

                        bw.Write(dirMap[e.DirectoryPath]);
                        bw.Write(e.Name);
                        bw.Write(e.Size);
                        bw.Write(e.LastModifiedUtcTicks);
                        bw.Write(e.Frn);
                        byte flags = (byte)((e.IsDirectory ? 1 : 0) | (e.IsHidden ? 2 : 0));
                        bw.Write(flags);
                    }
                }

                File.Move(tmpPath, targetPath, overwrite: true);
                return true;
            }
            catch
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                return false;
            }
        }
    }

    public static bool TryLoadDrive(
        char driveLetter,
        string[] excludedForDrive,
        bool calculateFolderSizes,
        out FileEntry[] entries,
        out DateTime savedUtc)
    {
        entries = Array.Empty<FileEntry>();
        savedUtc = DateTime.MinValue;
        driveLetter = char.ToUpperInvariant(driveLetter);

        string path = GetCachePath(driveLetter);
        if (!File.Exists(path))
            return false;

        try
        {
            ulong expectedHash = ComputeConfigHash(excludedForDrive, calculateFolderSizes);

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var bs = new BufferedStream(gz, 65536);
            using var br = new BinaryReader(bs, Encoding.UTF8);

            if (br.ReadUInt32() != Magic) return false;
            if (br.ReadInt32() != FormatVersion) return false;

            long savedTicks = br.ReadInt64();
            ulong cfgHash = br.ReadUInt64();
            if (cfgHash != expectedHash)
                return false;

            int dirCount = br.ReadInt32();
            int entryCount = br.ReadInt32();
            if (dirCount < 0 || entryCount < 0 || entryCount > 50_000_000)
                return false;

            var dirs = new string[dirCount];
            for (int i = 0; i < dirCount; i++)
                dirs[i] = br.ReadString();

            var result = new FileEntry[entryCount];
            for (int i = 0; i < entryCount; i++)
            {
                int dirIdx = br.ReadInt32();
                string dirPath = (uint)dirIdx < (uint)dirCount ? dirs[dirIdx] : string.Empty;
                string name = br.ReadString();
                long size = br.ReadInt64();
                long mtime = br.ReadInt64();
                ulong frn = br.ReadUInt64();
                byte flags = br.ReadByte();
                bool isDir = (flags & 1) != 0;
                bool isHidden = (flags & 2) != 0;

                if (size == -2)
                    size = -1; // Avoid displaying stuck "..." if saved before metadata enrichment finished

                result[i] = new FileEntry(name, dirPath, size, mtime, frn, isDir, driveLetter, isHidden);
            }

            entries = result;
            savedUtc = new DateTime(savedTicks, DateTimeKind.Utc);
            return true;
        }
        catch
        {
            entries = Array.Empty<FileEntry>();
            return false;
        }
    }

    public static long GetTotalCacheSizeBytes()
    {
        try
        {
            if (!Directory.Exists(CacheDirectory))
                return 0;

            long sum = 0;
            foreach (string f in Directory.EnumerateFiles(CacheDirectory, "drive_*.bzc"))
            {
                try { sum += new FileInfo(f).Length; } catch { }
            }
            return sum;
        }
        catch
        {
            return 0;
        }
    }

    public static void ClearAll()
    {
        try
        {
            if (!Directory.Exists(CacheDirectory))
                return;

            foreach (string f in Directory.EnumerateFiles(CacheDirectory, "*.bzc*"))
            {
                try { File.Delete(f); } catch { }
            }
        }
        catch { }
    }
}
