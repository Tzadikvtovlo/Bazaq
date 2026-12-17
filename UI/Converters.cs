using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using Bazaq.Helpers;
using Bazaq.Models;
using FlowDir = System.Windows.FlowDirection;

namespace Bazaq.UI;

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
        // In RightToLeft flow, Left means visual right; in LeftToRight flow, Right means visual right.
        return SmartNameFlowDirectionConverter.ContainsHebrew(name) ? TextAlignment.Left : TextAlignment.Right;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
