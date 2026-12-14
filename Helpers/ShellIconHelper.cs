using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Bazaq.Native;

namespace Bazaq.Helpers;

public static class ShellIconHelper
{
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? GetIcon(string fileName, bool isDirectory)
    {
        string key;
        if (isDirectory)
        {
            key = "__DIR__";
        }
        else
        {
            int idx = fileName.LastIndexOf('.');
            key = (idx > 0 && idx < fileName.Length - 1) ? fileName[idx..] : "__FILE__";
        }

        return Cache.GetOrAdd(key, k => ExtractShellIcon(k, isDirectory));
    }

    private static ImageSource? ExtractShellIcon(string key, bool isDirectory)
    {
        string fakeName = isDirectory ? "folder" : (key == "__FILE__" ? "file" : $"file{key}");
        uint attrs = isDirectory ? Win32Native.FILE_ATTRIBUTE_DIRECTORY : 0x80u; // FILE_ATTRIBUTE_NORMAL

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
}
