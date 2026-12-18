using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Bazaq.Native;

namespace Bazaq.Helpers;

public static class ShellIconHelper
{
    private static readonly ConcurrentDictionary<string, ImageSource?> SmallCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, ImageSource?> LargeCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<int, ImageSource?> SmallByIconIndex = new();
    private static readonly ConcurrentDictionary<int, ImageSource?> LargeByIconIndex = new();
    private static readonly ConcurrentDictionary<string, Task<ImageSource?>> PendingSmall = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Task<ImageSource?>> PendingLarge = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim ExtractGate = new(4, 4);

    private static volatile ImageSource? _genericSmallFile;
    private static volatile ImageSource? _genericSmallDir;
    private static volatile ImageSource? _genericLargeFile;
    private static volatile ImageSource? _genericLargeDir;
    private static int _prewarmStarted;

    private static readonly string[] CommonExtensions =
    {
        ".exe", ".msi", ".pdf", ".txt", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx",
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".svg", ".ico",
        ".mp3", ".wav", ".flac", ".m4a", ".mp4", ".mkv", ".avi", ".mov",
        ".zip", ".rar", ".7z", ".iso", ".dll", ".sys", ".ini", ".cfg", ".log",
        ".json", ".xml", ".html", ".htm", ".css", ".js", ".cs", ".py", ".lnk", ".url",
        ".bat", ".cmd", ".ps1", ".dat", ".rtf", ".csv", ".md",
        ".ttf", ".otf", ".woff", ".woff2", ".cdf-ms", ".mui", ".cab", ".cat", ".man",
        ".pak", ".bin", ".db", ".sqlite", ".tmp", ".bak", ".000"
    };

    public static string GetIconKey(string fileName, bool isDirectory)
    {
        if (isDirectory) return "__DIR__";
        int idx = fileName.LastIndexOf('.');
        return (idx > 0 && idx < fileName.Length - 1) ? fileName[idx..] : "__FILE__";
    }

    public static ImageSource? GetIcon(string fileName, bool isDirectory) =>
        GetIconInternal(fileName, isDirectory, large: false);

    public static ImageSource? GetLargeIcon(string fileName, bool isDirectory) =>
        GetIconInternal(fileName, isDirectory, large: true);

    public static bool TryGetCachedIconByKey(string key, bool large, out ImageSource? icon)
    {
        var cache = large ? LargeCache : SmallCache;
        return cache.TryGetValue(key, out icon);
    }

    public static ImageSource? GetGenericPlaceholder(bool isDirectory, bool large)
    {
        if (large)
        {
            if (isDirectory)
                return _genericLargeDir ??= LargeCache.GetOrAdd("__DIR__", _ => ExtractShellIcon("__DIR__", true, true));
            return _genericLargeFile ??= LargeCache.GetOrAdd("__FILE__", _ => ExtractShellIcon("__FILE__", false, true));
        }
        else
        {
            if (isDirectory)
                return _genericSmallDir ??= SmallCache.GetOrAdd("__DIR__", _ => ExtractShellIcon("__DIR__", true, false));
            return _genericSmallFile ??= SmallCache.GetOrAdd("__FILE__", _ => ExtractShellIcon("__FILE__", false, false));
        }
    }

    public static Task<ImageSource?> GetOrLoadIconAsync(string key, bool isDirectory, bool large)
    {
        var cache = large ? LargeCache : SmallCache;
        if (cache.TryGetValue(key, out ImageSource? cached))
            return Task.FromResult(cached);

        var pending = large ? PendingLarge : PendingSmall;
        return pending.GetOrAdd(key, k => Task.Run(async () =>
        {
            await ExtractGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (cache.TryGetValue(k, out ImageSource? already))
                    return already;

                ImageSource? extracted = ExtractShellIcon(k, isDirectory, large);
                cache.TryAdd(k, extracted);
                return extracted;
            }
            finally
            {
                ExtractGate.Release();
                pending.TryRemove(k, out _);
            }
        }));
    }

    public static void PrefetchKeys(IReadOnlyList<(string Key, bool IsDirectory)> keys, bool large)
    {
        if (keys.Count == 0) return;
        var cache = large ? LargeCache : SmallCache;
        var list = new List<(string Key, bool IsDirectory)>(keys.Count);
        for (int i = 0; i < keys.Count; i++)
        {
            var item = keys[i];
            if (!cache.ContainsKey(item.Key))
                list.Add(item);
        }
        if (list.Count == 0) return;

        _ = Task.Run(() =>
        {
            for (int i = 0; i < list.Count; i++)
            {
                var (k, isDir) = list[i];
                if (!cache.ContainsKey(k))
                    _ = GetOrLoadIconAsync(k, isDir, large);
            }
        });
    }

    public static void PrewarmCommonExtensionsAsync()
    {
        if (Interlocked.Exchange(ref _prewarmStarted, 1) != 0)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                _genericLargeDir ??= LargeCache.GetOrAdd("__DIR__", _ => ExtractShellIcon("__DIR__", true, true));
                _genericLargeFile ??= LargeCache.GetOrAdd("__FILE__", _ => ExtractShellIcon("__FILE__", false, true));
                _genericSmallDir ??= SmallCache.GetOrAdd("__DIR__", _ => ExtractShellIcon("__DIR__", true, false));
                _genericSmallFile ??= SmallCache.GetOrAdd("__FILE__", _ => ExtractShellIcon("__FILE__", false, false));

                foreach (string ext in CommonExtensions)
                {
                    LargeCache.GetOrAdd(ext, k => ExtractShellIcon(k, false, true));
                    SmallCache.GetOrAdd(ext, k => ExtractShellIcon(k, false, false));
                }
            }
            catch { }
        });
    }

    private static ImageSource? GetIconInternal(string fileName, bool isDirectory, bool large)
    {
        string key = GetIconKey(fileName, isDirectory);
        var cache = large ? LargeCache : SmallCache;
        return cache.GetOrAdd(key, k => ExtractShellIcon(k, isDirectory, large));
    }

    private static ImageSource? ExtractShellIcon(string key, bool isDirectory, bool large)
    {
        string fakeName = isDirectory ? "folder" : (key == "__FILE__" ? "file" : $"file{key}");
        uint attrs = isDirectory ? Win32Native.FILE_ATTRIBUTE_DIRECTORY : 0x80u;

        IntPtr idxRes = Win32Native.SHGetFileInfoW(
            fakeName,
            attrs,
            out Win32Native.SHFILEINFOW idxInfo,
            (uint)Marshal.SizeOf<Win32Native.SHFILEINFOW>(),
            Win32Native.SHGFI_SYSICONINDEX | Win32Native.SHGFI_USEFILEATTRIBUTES);

        if (idxRes != IntPtr.Zero)
        {
            var byIndexCache = large ? LargeByIconIndex : SmallByIconIndex;
            if (byIndexCache.TryGetValue(idxInfo.iIcon, out ImageSource? byIdx))
                return byIdx;

            if (large)
            {
                ImageSource? jumbo = ExtractFromImageList(idxInfo.iIcon, Win32Native.SHIL_JUMBO, requireHighResContent: true)
                                  ?? ExtractFromImageList(idxInfo.iIcon, Win32Native.SHIL_EXTRALARGE, requireHighResContent: false);
                if (jumbo is not null)
                    return byIndexCache.GetOrAdd(idxInfo.iIcon, jumbo);
            }
        }

        uint sizeFlag = large ? Win32Native.SHGFI_LARGEICON : Win32Native.SHGFI_SMALLICON;
        IntPtr res = Win32Native.SHGetFileInfoW(
            fakeName,
            attrs,
            out Win32Native.SHFILEINFOW shfi,
            (uint)Marshal.SizeOf<Win32Native.SHFILEINFOW>(),
            Win32Native.SHGFI_ICON | sizeFlag | Win32Native.SHGFI_USEFILEATTRIBUTES);

        if (res == IntPtr.Zero || shfi.hIcon == IntPtr.Zero)
            return null;

        try
        {
            BitmapSource bmp = Imaging.CreateBitmapSourceFromHIcon(
                shfi.hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bmp.Freeze();
            if (idxRes != IntPtr.Zero)
                (large ? LargeByIconIndex : SmallByIconIndex).TryAdd(idxInfo.iIcon, bmp);
            return bmp;
        }
        catch
        {
            return null;
        }
        finally
        {
            Win32Native.DestroyIcon(shfi.hIcon);
        }
    }

    private static BitmapSource? ExtractFromImageList(int iconIndex, int imageListType, bool requireHighResContent)
    {
        Guid iid = Win32Native.IID_IImageList;
        Win32Native.IImageList? imgList = null;
        IntPtr hIcon = IntPtr.Zero;
        try
        {
            int hr = Win32Native.SHGetImageList(imageListType, ref iid, out imgList);
            if (hr != 0 || imgList is null)
                return null;

            int hrIcon = imgList.GetIcon(iconIndex, Win32Native.ILD_TRANSPARENT, out hIcon);
            if (hrIcon != 0 || hIcon == IntPtr.Zero)
                return null;

            BitmapSource bmp = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());

            if (requireHighResContent && !HasHighResContent(bmp, 68))
                return null;

            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hIcon != IntPtr.Zero)
                Win32Native.DestroyIcon(hIcon);
            if (imgList is not null)
                Marshal.ReleaseComObject(imgList);
        }
    }

    private static bool HasHighResContent(BitmapSource bmp, int thresholdPx)
    {
        int w = bmp.PixelWidth;
        int h = bmp.PixelHeight;
        if (w <= thresholdPx && h <= thresholdPx)
            return true;

        int stride = w * 4;
        byte[] pixels = new byte[stride * h];
        bmp.CopyPixels(pixels, stride, 0);

        for (int y = thresholdPx; y < h; y += 3)
        {
            int rowOff = y * stride;
            for (int x = 0; x < w; x += 3)
            {
                if (pixels[rowOff + x * 4 + 3] > 8)
                    return true;
            }
        }

        for (int y = 0; y < thresholdPx; y += 3)
        {
            int rowOff = y * stride;
            for (int x = thresholdPx; x < w; x += 3)
            {
                if (pixels[rowOff + x * 4 + 3] > 8)
                    return true;
            }
        }

        return false;
    }
}
