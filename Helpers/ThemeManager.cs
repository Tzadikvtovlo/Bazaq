
using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Bazaq.Models;
using Bazaq.Native;
using Microsoft.Win32;
using MediaColor = System.Windows.Media.Color;

namespace Bazaq.Helpers;

public static class ThemeManager
{
    public static bool IsCurrentlyDark { get; private set; }

    public static void Apply(ThemePreference pref)
    {
        bool dark = pref switch
        {
            ThemePreference.Dark => true,
            ThemePreference.Light => false,
            _ => DetectSystemDarkMode()
        };

        IsCurrentlyDark = dark;
        ResourceDictionary res = System.Windows.Application.Current.Resources;

        if (dark)
        {
            SetBrush(res, "BgWindow", "#0F1115");
            SetBrush(res, "BgSurface", "#161920");
            SetBrush(res, "BgSurfaceAlt", "#1C2029");
            SetBrush(res, "BgInput", "#12141A");
            SetBrush(res, "BgHover", "#222733");
            SetBrush(res, "BgSelected", "#1F2D4A");
            SetBrush(res, "BorderSubtle", "#252A36");
            SetBrush(res, "BorderStrong", "#363D4F");
            SetBrush(res, "TextPrimary", "#F1F3F7");
            SetBrush(res, "TextSecondary", "#9AA3B2");
            SetBrush(res, "TextMuted", "#646D7E");
            SetBrush(res, "AccentPrimary", "#5E81F4");
            SetBrush(res, "AccentHover", "#7493F7");
            SetBrush(res, "AccentSubtle", "#192236");
            SetBrush(res, "AccentBorder", "#2D3E63");
            SetBrush(res, "AccentText", "#FFFFFF");
            SetBrush(res, "UsbBannerBg", "#192236");
            SetBrush(res, "UsbBannerBorder", "#2D3E63");
            SetBrush(res, "SuccessGreen", "#4ADE80");
            SetBrush(res, "DangerRed", "#EF6B6B");
            SetBrush(res, "WarningAmber", "#E5B567");
        }
        else
        {
            SetBrush(res, "BgWindow", "#F5F6F8");
            SetBrush(res, "BgSurface", "#FFFFFF");
            SetBrush(res, "BgSurfaceAlt", "#F0F2F5");
            SetBrush(res, "BgInput", "#FAFBFD");
            SetBrush(res, "BgHover", "#ECEFF4");
            SetBrush(res, "BgSelected", "#E5ECFC");
            SetBrush(res, "BorderSubtle", "#E3E6EC");
            SetBrush(res, "BorderStrong", "#C9CFD9");
            SetBrush(res, "TextPrimary", "#141821");
            SetBrush(res, "TextSecondary", "#525B6C");
            SetBrush(res, "TextMuted", "#8B93A3");
            SetBrush(res, "AccentPrimary", "#3B5BDB");
            SetBrush(res, "AccentHover", "#2F4BC4");
            SetBrush(res, "AccentSubtle", "#EEF2FF");
            SetBrush(res, "AccentBorder", "#C7D4FA");
            SetBrush(res, "AccentText", "#FFFFFF");
            SetBrush(res, "UsbBannerBg", "#EEF2FF");
            SetBrush(res, "UsbBannerBorder", "#C7D4FA");
            SetBrush(res, "SuccessGreen", "#16A34A");
            SetBrush(res, "DangerRed", "#DC2626");
            SetBrush(res, "WarningAmber", "#B45309");
        }

        if (System.Windows.Application.Current is not null)
        {
            foreach (Window win in System.Windows.Application.Current.Windows)
                ApplyWindowChrome(win);
        }
    }

    public static void ApplyWindowChrome(Window window)
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int useDark = IsCurrentlyDark ? 1 : 0;
            Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));

            int captionColor = IsCurrentlyDark ? ToColorRef("#0F1115") : ToColorRef("#F5F6F8");
            int textColor = IsCurrentlyDark ? ToColorRef("#F1F3F7") : ToColorRef("#141821");
            int borderColor = IsCurrentlyDark ? ToColorRef("#252A36") : ToColorRef("#E3E6EC");

            Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_CAPTION_COLOR, ref captionColor, sizeof(int));
            Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_TEXT_COLOR, ref textColor, sizeof(int));
            Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));
        }
        catch
        {
            // Older Windows 10 builds ignore DWM caption colors gracefully
        }
    }

    private static int ToColorRef(string hex)
    {
        var c = (MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        return c.R | (c.G << 8) | (c.B << 16);
    }

    private static bool DetectSystemDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            object? val = key?.GetValue("AppsUseLightTheme");
            if (val is int i)
                return i == 0;
        }
        catch { }
        return false;
    }

    private static void SetBrush(ResourceDictionary res, string key, string hex)
    {
        var color = (MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        res[key] = brush;
    }
}

