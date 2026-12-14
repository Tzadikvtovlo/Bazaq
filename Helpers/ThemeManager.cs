using System;
using System.Windows;
using System.Windows.Media;
using Bazaq.Models;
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
            SetBrush(res, "BgWindow", "#18191C");
            SetBrush(res, "BgSurface", "#212328");
            SetBrush(res, "BgSurfaceAlt", "#282B32");
            SetBrush(res, "BgInput", "#1B1D21");
            SetBrush(res, "BgHover", "#2E323A");
            SetBrush(res, "BgSelected", "#1E3A5F");
            SetBrush(res, "BorderSubtle", "#32353D");
            SetBrush(res, "BorderStrong", "#464B57");
            SetBrush(res, "TextPrimary", "#F3F4F6");
            SetBrush(res, "TextSecondary", "#A1A7B3");
            SetBrush(res, "TextMuted", "#767D8A");
            SetBrush(res, "AccentPrimary", "#3B82F6");
            SetBrush(res, "AccentHover", "#60A5FA");
            SetBrush(res, "AccentSubtle", "#1E2D45");
            SetBrush(res, "AccentText", "#FFFFFF");
            SetBrush(res, "UsbBannerBg", "#1B2E26");
            SetBrush(res, "UsbBannerBorder", "#2D5A45");
            SetBrush(res, "SuccessGreen", "#34D399");
            SetBrush(res, "DangerRed", "#F87171");
            SetBrush(res, "WarningAmber", "#FBBF24");
        }
        else
        {
            SetBrush(res, "BgWindow", "#F4F6F9");
            SetBrush(res, "BgSurface", "#FFFFFF");
            SetBrush(res, "BgSurfaceAlt", "#F8FAFC");
            SetBrush(res, "BgInput", "#FFFFFF");
            SetBrush(res, "BgHover", "#EEF2F6");
            SetBrush(res, "BgSelected", "#DBEAFE");
            SetBrush(res, "BorderSubtle", "#E2E8F0");
            SetBrush(res, "BorderStrong", "#CBD5E1");
            SetBrush(res, "TextPrimary", "#0F172A");
            SetBrush(res, "TextSecondary", "#475569");
            SetBrush(res, "TextMuted", "#94A3B8");
            SetBrush(res, "AccentPrimary", "#2563EB");
            SetBrush(res, "AccentHover", "#1D4ED8");
            SetBrush(res, "AccentSubtle", "#EFF6FF");
            SetBrush(res, "AccentText", "#FFFFFF");
            SetBrush(res, "UsbBannerBg", "#ECFDF5");
            SetBrush(res, "UsbBannerBorder", "#A7F3D0");
            SetBrush(res, "SuccessGreen", "#059669");
            SetBrush(res, "DangerRed", "#DC2626");
            SetBrush(res, "WarningAmber", "#D97706");
        }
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
