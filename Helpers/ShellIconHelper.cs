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
    private static readonly ConcurrentDictionary<(string Key, int TargetPx), ImageSource?> LargeCache = new();
    private static readonly ConcurrentDictionary<int, ImageSource?> SmallByIconIndex = new();
    private static readonly ConcurrentDictionary<int, BitmapSource?> LargeRawByIconIndex = new();
    private static readonly ConcurrentDictionary<long, ImageSource?> LargeBakedByIconAndPx = new();
    private static readonly ConcurrentDictionary<string, int> KeyToIconIndex = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Task<ImageSource?>> PendingSmall = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<(string Key, int TargetPx), Task<ImageSource?>> PendingLarge = new();
    private static readonly SemaphoreSlim ExtractGate = new(4, 4);
    private static readonly SemaphoreSlim PrefetchGate = new(2, 2);

    private static volatile ImageSource? _genericSmallFile;
    private static volatile ImageSource? _genericSmallDir;
    private static long _prefetchGeneration;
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
        GetSmallIconInternal(fileName, isDirectory);

    public static ImageSource? GetLargeIcon(string fileName, bool isDirectory, int targetPx = 48)
    {
        targetPx = NormalizeTargetPx(targetPx);
        string key = GetIconKey(fileName, isDirectory);
        if (TryGetCachedLargeIconByKey(key, targetPx, out ImageSource? cached))
            return cached;
        ImageSource? extracted = ExtractLargeShellIcon(key, isDirectory, targetPx);
        LargeCache.TryAdd((key, targetPx), extracted);
        return extracted;
    }

    public static bool TryGetCachedIconByKey(string key, bool large, out ImageSource? icon, int targetPx = 48)
    {
        if (!large)
            return SmallCache.TryGetValue(key, out icon);
        return TryGetCachedLargeIconByKey(key, targetPx, out icon);
    }

    public static bool TryGetCachedLargeIconByKey(string key, int targetPx, out ImageSource? icon)
    {
        targetPx = NormalizeTargetPx(targetPx);
        if (LargeCache.TryGetValue((key, targetPx), out icon) && icon is not null)
            return true;

        if (KeyToIconIndex.TryGetValue(key, out int iIcon))
        {
            long packKey = PackIconPx(iIcon, targetPx);
            if (LargeBakedByIconAndPx.TryGetValue(packKey, out icon) && icon is not null)
            {
                LargeCache.TryAdd((key, targetPx), icon);
                return true;
            }
            if (LargeRawByIconIndex.TryGetValue(iIcon, out BitmapSource? raw) && raw is not null)
            {
                icon = DownscaleFant(raw, targetPx);
                LargeBakedByIconAndPx.TryAdd(packKey, icon);
                LargeCache.TryAdd((key, targetPx), icon);
                return true;
            }
        }

        icon = null;
        return false;
    }

    public static ImageSource? GetGenericPlaceholder(bool isDirectory, bool large, int targetPx = 48)
    {
        if (large)
        {
            targetPx = NormalizeTargetPx(targetPx);
            string key = isDirectory ? "__DIR__" : "__FILE__";
            if (TryGetCachedLargeIconByKey(key, targetPx, out ImageSource? cached))
                return cached;
            ImageSource? img = ExtractLargeShellIcon(key, isDirectory, targetPx);
            LargeCache.TryAdd((key, targetPx), img);
            return img;
        }
        else
        {
            if (isDirectory)
                return _genericSmallDir ??= SmallCache.GetOrAdd("__DIR__", _ => ExtractSmallShellIcon("__DIR__", true));
            return _genericSmallFile ??= SmallCache.GetOrAdd("__FILE__", _ => ExtractSmallShellIcon("__FILE__", false));
        }
    }

    public static Task<ImageSource?> GetOrLoadIconAsync(string key, bool isDirectory, bool large, int targetPx = 48)
    {
        if (!large)
        {
            if (SmallCache.TryGetValue(key, out ImageSource? sc))
                return Task.FromResult(sc);

            return PendingSmall.GetOrAdd(key, k => Task.Run(async () =>
            {
                await ExtractGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (SmallCache.TryGetValue(k, out ImageSource? already))
                        return already;
                    ImageSource? extracted = ExtractSmallShellIcon(k, isDirectory);
                    SmallCache.TryAdd(k, extracted);
                    return extracted;
                }
                finally
                {
                    ExtractGate.Release();
                    PendingSmall.TryRemove(k, out _);
                }
            }));
        }

        targetPx = NormalizeTargetPx(targetPx);
        if (TryGetCachedLargeIconByKey(key, targetPx, out ImageSource? cached))
            return Task.FromResult(cached);

        var cacheKey = (key, targetPx);
        return PendingLarge.GetOrAdd(cacheKey, ck => Task.Run(async () =>
        {
            await ExtractGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (TryGetCachedLargeIconByKey(ck.Key, ck.TargetPx, out ImageSource? already))
                    return already;
                ImageSource? extracted = ExtractLargeShellIcon(ck.Key, isDirectory, ck.TargetPx);
                LargeCache.TryAdd(ck, extracted);
                return extracted;
            }
            finally
            {
                ExtractGate.Release();
                PendingLarge.TryRemove(ck, out _);
            }
        }));
    }

    public static void PrefetchKeys(IReadOnlyList<(string Key, bool IsDirectory)> keys, bool large, int targetPx = 48)
    {
        if (keys.Count == 0) return;

        long myGen = Interlocked.Increment(ref _prefetchGeneration);
        targetPx = NormalizeTargetPx(targetPx);

        var list = new List<(string Key, bool IsDirectory)>(Math.Min(24, keys.Count));
        for (int i = 0; i < keys.Count && list.Count < 24; i++)
        {
            var item = keys[i];
            bool hit = large
                ? TryGetCachedLargeIconByKey(item.Key, targetPx, out _)
                : SmallCache.ContainsKey(item.Key);
            if (!hit)
                list.Add(item);
        }

        if (list.Count == 0) return;

        _ = Task.Run(async () =>
        {
            if (Volatile.Read(ref _prefetchGeneration) != myGen)
                return;

            await PrefetchGate.WaitAsync().ConfigureAwait(false);
            try
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (Volatile.Read(ref _prefetchGeneration) != myGen)
                        return;

                    var (k, isDir) = list[i];
                    if (large)
                    {
                        if (!TryGetCachedLargeIconByKey(k, targetPx, out _))
                        {
                            ImageSource? extracted = ExtractLargeShellIcon(k, isDir, targetPx);
                            LargeCache.TryAdd((k, targetPx), extracted);
                        }
                    }
                    else
                    {
                        if (!SmallCache.ContainsKey(k))
                        {
                            ImageSource? extracted = ExtractSmallShellIcon(k, isDir);
                            SmallCache.TryAdd(k, extracted);
                        }
                    }
                }
            }
            finally
            {
                PrefetchGate.Release();
            }
        });
    }

    public static void PrewarmCommonExtensionsAsync(int targetPx = 48)
    {
        if (Interlocked.Exchange(ref _prewarmStarted, 1) != 0)
            return;

        targetPx = NormalizeTargetPx(targetPx);
        _ = Task.Run(() =>
        {
            try
            {
                GetGenericPlaceholder(true, true, targetPx);
                GetGenericPlaceholder(false, true, targetPx);
                _genericSmallDir ??= SmallCache.GetOrAdd("__DIR__", _ => ExtractSmallShellIcon("__DIR__", true));
                _genericSmallFile ??= SmallCache.GetOrAdd("__FILE__", _ => ExtractSmallShellIcon("__FILE__", false));

                foreach (string ext in CommonExtensions)
                {
                    LargeCache.GetOrAdd((ext, targetPx), ck => ExtractLargeShellIcon(ck.Key, false, ck.TargetPx));
                    SmallCache.GetOrAdd(ext, k => ExtractSmallShellIcon(k, false));
                }
            }
            catch { }
        });
    }

    private static ImageSource? GetSmallIconInternal(string fileName, bool isDirectory)
    {
        string key = GetIconKey(fileName, isDirectory);
        return SmallCache.GetOrAdd(key, k => ExtractSmallShellIcon(k, isDirectory));
    }

    private static int ResolveIconIndex(string key, bool isDirectory, out string fakeName, out uint attrs)
    {
        fakeName = isDirectory ? "folder" : (key == "__FILE__" ? "file" : $"file{key}");
        attrs = isDirectory ? Win32Native.FILE_ATTRIBUTE_DIRECTORY : 0x80u;

        if (KeyToIconIndex.TryGetValue(key, out int cachedIdx))
            return cachedIdx;

        IntPtr idxRes = Win32Native.SHGetFileInfoW(
            fakeName,
            attrs,
            out Win32Native.SHFILEINFOW idxInfo,
            (uint)Marshal.SizeOf<Win32Native.SHFILEINFOW>(),
            Win32Native.SHGFI_SYSICONINDEX | Win32Native.SHGFI_USEFILEATTRIBUTES);

        if (idxRes != IntPtr.Zero)
        {
            KeyToIconIndex.TryAdd(key, idxInfo.iIcon);
            return idxInfo.iIcon;
        }

        return -1;
    }

    private static ImageSource? ExtractLargeShellIcon(string key, bool isDirectory, int targetPx)
    {
        int iIcon = ResolveIconIndex(key, isDirectory, out string fakeName, out uint attrs);
        if (iIcon >= 0)
        {
            long packKey = PackIconPx(iIcon, targetPx);
            if (LargeBakedByIconAndPx.TryGetValue(packKey, out ImageSource? bakedCached))
                return bakedCached;

            BitmapSource? raw = LargeRawByIconIndex.GetOrAdd(iIcon, id =>
                ExtractFromImageList(id, Win32Native.SHIL_JUMBO, requireHighResContent: true)
                ?? ExtractFromImageList(id, Win32Native.SHIL_EXTRALARGE, requireHighResContent: false));

            if (raw is not null)
            {
                ImageSource baked = DownscaleFant(raw, targetPx);
                return LargeBakedByIconAndPx.GetOrAdd(packKey, baked);
            }
        }

        IntPtr res = Win32Native.SHGetFileInfoW(
            fakeName,
            attrs,
            out Win32Native.SHFILEINFOW shfi,
            (uint)Marshal.SizeOf<Win32Native.SHFILEINFOW>(),
            Win32Native.SHGFI_ICON | Win32Native.SHGFI_LARGEICON | Win32Native.SHGFI_USEFILEATTRIBUTES);

        if (res == IntPtr.Zero || shfi.hIcon == IntPtr.Zero)
            return null;

        try
        {
            BitmapSource bmp = Imaging.CreateBitmapSourceFromHIcon(
                shfi.hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bmp.Freeze();

            ImageSource baked = DownscaleFant(bmp, targetPx);
            if (iIcon >= 0)
            {
                LargeRawByIconIndex.TryAdd(iIcon, bmp);
                LargeBakedByIconAndPx.TryAdd(PackIconPx(iIcon, targetPx), baked);
            }
            return baked;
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

    private static ImageSource? ExtractSmallShellIcon(string key, bool isDirectory)
    {
        int iIcon = ResolveIconIndex(key, isDirectory, out string fakeName, out uint attrs);
        if (iIcon >= 0 && SmallByIconIndex.TryGetValue(iIcon, out ImageSource? byIdx))
            return byIdx;

        IntPtr res = Win32Native.SHGetFileInfoW(
            fakeName,
            attrs,
            out Win32Native.SHFILEINFOW shfi,
            (uint)Marshal.SizeOf<Win32Native.SHFILEINFOW>(),
            Win32Native.SHGFI_ICON | Win32Native.SHGFI_SMALLICON | Win32Native.SHGFI_USEFILEATTRIBUTES);

        if (res == IntPtr.Zero || shfi.hIcon == IntPtr.Zero)
            return null;

        try
        {
            BitmapSource bmp = Imaging.CreateBitmapSourceFromHIcon(
                shfi.hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bmp.Freeze();
            if (iIcon >= 0)
                SmallByIconIndex.TryAdd(iIcon, bmp);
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

    private static BitmapSource DownscaleFant(BitmapSource src, int targetPx)
    {
        // Target DIP is fixed at 48x48; set bitmap DPI = targetPx * 96 / 48 so GPU blits 1:1 physical pixels.
        double targetDpi = targetPx * 2.0; // (targetPx / 48.0) * 96.0
        if (src.PixelWidth == targetPx && src.PixelHeight == targetPx && Math.Abs(src.DpiX - targetDpi) < 0.25)
            return src;

        var dv = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
        using (DrawingContext dc = dv.RenderOpen())
        {
            dc.DrawImage(src, new Rect(0, 0, 48.0, 48.0));
        }

        var rtb = new RenderTargetBitmap(targetPx, targetPx, targetDpi, targetDpi, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    private static int NormalizeTargetPx(int px) => Math.Clamp(px, 32, 192);

    private static long PackIconPx(int iIcon, int targetPx) => ((long)iIcon << 16) | (uint)targetPx;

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
