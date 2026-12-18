using System;
using System.Collections.Concurrent;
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
    private static readonly ConcurrentDictionary<string, Task<ImageSource?>> PendingSmall = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Task<ImageSource?>> PendingLarge = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim ExtractGate = new(2, 2);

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
        ".bat", ".cmd", ".ps1", ".dat", ".rtf", ".csv", ".md"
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

    public static void PrewarmCommonExtensionsAsync()
    {
        if (Interlocked.Exchange(ref _prewarmStarted, 1) != 0)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                _genericSmallDir ??= SmallCache.GetOrAdd("__DIR__", _ => ExtractShellIcon("__DIR__", true, false));
                _genericSmallFile ??= SmallCache.GetOrAdd("__FILE__", _ => ExtractShellIcon("__FILE__", false, false));
                _genericLargeDir ??= LargeCache.GetOrAdd("__DIR__", _ => ExtractShellIcon("__DIR__", true, true));
                _genericLargeFile ??= LargeCache.GetOrAdd("__FILE__", _ => ExtractShellIcon("__FILE__", false, true));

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

        if (large)
        {
            ImageSource? extraLarge = ExtractExtraLargeIcon(fakeName, attrs);
            if (extraLarge is not null)
                return extraLarge;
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

    private static ImageSource? ExtractExtraLargeIcon(string fakeName, uint attrs)
    {
        IntPtr res = Win32Native.SHGetFileInfoW(
            fakeName,
            attrs,
            out Win32Native.SHFILEINFOW shfi,
            (uint)Marshal.SizeOf<Win32Native.SHFILEINFOW>(),
            Win32Native.SHGFI_SYSICONINDEX | Win32Native.SHGFI_USEFILEATTRIBUTES);

        if (res == IntPtr.Zero)
            return null;

        Guid iid = Win32Native.IID_IImageList;
        Win32Native.IImageList? imgList = null;
        IntPtr hIcon = IntPtr.Zero;
        try
        {
            int hr = Win32Native.SHGetImageList(Win32Native.SHIL_EXTRALARGE, ref iid, out imgList);
            if (hr != 0 || imgList is null)
                return null;

            int hrIcon = imgList.GetIcon(shfi.iIcon, Win32Native.ILD_TRANSPARENT, out hIcon);
            if (hrIcon != 0 || hIcon == IntPtr.Zero)
                return null;

            BitmapSource bmp = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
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
}
