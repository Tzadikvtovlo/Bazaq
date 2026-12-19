using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Bazaq.Helpers;
using Bazaq.Models;
using FlowDir = System.Windows.FlowDirection;
using WpfImage = System.Windows.Controls.Image;

namespace Bazaq.UI;

public static class AsyncShellIcon
{
    public static readonly DependencyProperty EntryProperty =
        DependencyProperty.RegisterAttached(
            "Entry",
            typeof(FileEntry),
            typeof(AsyncShellIcon),
            new PropertyMetadata(null, OnEntryOrSizeChanged));

    public static readonly DependencyProperty IsLargeProperty =
        DependencyProperty.RegisterAttached(
            "IsLarge",
            typeof(bool),
            typeof(AsyncShellIcon),
            new PropertyMetadata(false, OnEntryOrSizeChanged));

    private static readonly DependencyProperty PendingKeyProperty =
        DependencyProperty.RegisterAttached(
            "PendingKey",
            typeof(string),
            typeof(AsyncShellIcon),
            new PropertyMetadata(null));

    public static FileEntry? GetEntry(DependencyObject obj) => (FileEntry?)obj.GetValue(EntryProperty);
    public static void SetEntry(DependencyObject obj, FileEntry? value) => obj.SetValue(EntryProperty, value);

    public static bool GetIsLarge(DependencyObject obj) => (bool)obj.GetValue(IsLargeProperty);
    public static void SetIsLarge(DependencyObject obj, bool value) => obj.SetValue(IsLargeProperty, value);

    private static string? GetPendingKey(DependencyObject obj) => (string?)obj.GetValue(PendingKeyProperty);
    private static void SetPendingKey(DependencyObject obj, string? value) => obj.SetValue(PendingKeyProperty, value);

    private static int ResolveTargetPx(WpfImage img)
    {
        double scale = VisualTreeHelper.GetDpi(img).DpiScaleX;
        if (scale <= 0.1 && System.Windows.Application.Current?.MainWindow is Window mw)
            scale = VisualTreeHelper.GetDpi(mw).DpiScaleX;
        if (scale <= 0.1) scale = 1.0;
        return Math.Clamp((int)Math.Round(48.0 * scale), 32, 192);
    }

    private static void OnEntryOrSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not WpfImage img)
            return;

        FileEntry? entry = GetEntry(img);
        if (entry is null)
        {
            img.ClearValue(PendingKeyProperty);
            img.Source = null;
            return;
        }

        bool large = GetIsLarge(img);
        int targetPx = large ? ResolveTargetPx(img) : 16;
        string key = ShellIconHelper.GetIconKey(entry.Name, entry.IsDirectory);
        string fullTag = large ? $"L:{targetPx}:{key}" : $"S:{key}";

        if (string.Equals(GetPendingKey(img), fullTag, StringComparison.Ordinal) && img.Source is not null)
            return;

        SetPendingKey(img, fullTag);

        if (ShellIconHelper.TryGetCachedIconByKey(key, large, out ImageSource? cached, targetPx) && cached is not null)
        {
            img.Source = cached;
            return;
        }

        img.Source = ShellIconHelper.GetGenericPlaceholder(entry.IsDirectory, large, targetPx);

        bool isDir = entry.IsDirectory;
        _ = ShellIconHelper.GetOrLoadIconAsync(key, isDir, large, targetPx).ContinueWith(t =>
        {
            ImageSource? loaded = t.IsCompletedSuccessfully ? t.Result : null;
            if (loaded is null) return;

            img.Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
            {
                if (string.Equals(GetPendingKey(img), fullTag, StringComparison.Ordinal))
                    img.Source = loaded;
            });
        }, TaskScheduler.Default);
    }
}

public sealed class FileEntryIconConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is FileEntry entry)
            return ShellIconHelper.GetIcon(entry.Name, entry.IsDirectory);
        return null;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class LargeFileEntryIconConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is FileEntry entry)
            return ShellIconHelper.GetLargeIcon(entry.Name, entry.IsDirectory);
        return null;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        if (parameter is string s && s == "Invert") flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class StringNotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string str && !string.IsNullOrEmpty(str) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class SmartNameFlowDirectionConverter : IValueConverter
{
    public static bool ContainsHebrew(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c >= '\u0590' && c <= '\u05FF')
                return true;
        }
        return false;
    }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string? name = value as string;
        return ContainsHebrew(name) ? FlowDir.RightToLeft : FlowDir.LeftToRight;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class SmartNameTextAlignmentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string? name = value as string;
        return SmartNameFlowDirectionConverter.ContainsHebrew(name) ? TextAlignment.Left : TextAlignment.Right;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
