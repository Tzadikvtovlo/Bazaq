using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Bazaq.Helpers;
using Bazaq.Indexing;
using Bazaq.Models;
using Bazaq.Native;
using CheckBox = System.Windows.Controls.CheckBox;

namespace Bazaq.UI;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly DriveIndexManager _indexManager;
    private readonly Dictionary<char, CheckBox> _driveCheckBoxes = new();

    private uint _capturedModifiers;
    private uint _capturedVk;

    public bool DrivesSelectionChanged { get; private set; }
    public bool HotKeyChanged { get; private set; }
    public bool ThemeChanged { get; private set; }

    public SettingsWindow(AppSettings settings, DriveIndexManager indexManager)
    {
        InitializeComponent();
        _settings = settings;
        _indexManager = indexManager;

        _capturedModifiers = settings.HotKeyModifiers;
        _capturedVk = settings.HotKeyVirtualKey;

        LoadSettingsToUi();
    }

    private void LoadSettingsToUi()
    {
        SearchAsYouTypeCheck.IsChecked = _settings.SearchAsYouType;
        ClearWhenEmptyCheck.IsChecked = _settings.ClearResultsWhenEmpty;
        CalcFolderSizesCheck.IsChecked = _settings.CalculateFolderSizes;
        WatchNtfsCheck.IsChecked = _settings.WatchFixedNtfsDrives;
        AutoIndexUsbCheck.IsChecked = _settings.AutoIndexRemovableDrives;

        StartWithWindowsCheck.IsChecked = _settings.StartWithWindows;
        ShowTrayCheck.IsChecked = _settings.ShowTrayIcon;
        MinimizeToTrayCheck.IsChecked = _settings.MinimizeToTray;
        CloseToTrayCheck.IsChecked = _settings.CloseToTray;
        EnableHotKeyCheck.IsChecked = _settings.EnableGlobalHotKey;

        HotKeyBox.Text = FormatHotKey(_capturedModifiers, _capturedVk);

        foreach (ComboBoxItem item in MaxResultsCombo.Items)
        {
            if (int.TryParse(item.Tag?.ToString(), out int val) && val == _settings.MaxResultsDisplay)
            {
                MaxResultsCombo.SelectedItem = item;
                break;
            }
        }
        if (MaxResultsCombo.SelectedItem is null) MaxResultsCombo.SelectedIndex = 2;

        string themeTag = _settings.Theme.ToString();
        foreach (ComboBoxItem item in ThemeCombo.Items)
        {
            if (item.Tag?.ToString() == themeTag)
            {
                ThemeCombo.SelectedItem = item;
                break;
            }
        }

        FixedDrivesPanel.Children.Clear();
        _driveCheckBoxes.Clear();
        foreach (var di in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
        {
            char ltr = char.ToUpperInvariant(di.Name[0]);
            var cb = new CheckBox
            {
                Content = $"{ltr}: ({di.DriveFormat})",
                IsChecked = !_settings.ExcludedFixedDrives.Contains(ltr),
                Margin = new Thickness(0, 0, 16, 4),
                Foreground = (System.Windows.Media.Brush)FindResource("TextPrimary")
            };
            _driveCheckBoxes[ltr] = cb;
            FixedDrivesPanel.Children.Add(cb);
        }
    }

    private void HotKeyBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
            Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            return;
        }

        uint mods = 0;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) mods |= Win32Native.MOD_CONTROL;
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) mods |= Win32Native.MOD_ALT;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) mods |= Win32Native.MOD_SHIFT;
        if ((Keyboard.Modifiers & ModifierKeys.Windows) != 0) mods |= Win32Native.MOD_WIN;

        if (mods == 0) return; // Require at least one modifier key

        _capturedModifiers = mods;
        _capturedVk = (uint)KeyInterop.VirtualKeyFromKey(key);
        HotKeyBox.Text = FormatHotKey(_capturedModifiers, _capturedVk);
    }

    public static string FormatHotKey(uint mods, uint vk)
    {
        var parts = new List<string>(4);
        if ((mods & Win32Native.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((mods & Win32Native.MOD_ALT) != 0) parts.Add("Alt");
        if ((mods & Win32Native.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((mods & Win32Native.MOD_WIN) != 0) parts.Add("Win");

        string keyName = vk == 0xC0 ? "~" : KeyInterop.KeyFromVirtualKey((int)vk).ToString();
        parts.Add(keyName);
        return string.Join(" + ", parts);
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        bool prevStartup = _settings.StartWithWindows;
        bool prevCalcSizes = _settings.CalculateFolderSizes;
        var prevExcluded = new HashSet<char>(_settings.ExcludedFixedDrives);
        var prevTheme = _settings.Theme;

        _settings.SearchAsYouType = SearchAsYouTypeCheck.IsChecked == true;
        _settings.ClearResultsWhenEmpty = ClearWhenEmptyCheck.IsChecked == true;
        _settings.CalculateFolderSizes = CalcFolderSizesCheck.IsChecked == true;
        _settings.WatchFixedNtfsDrives = WatchNtfsCheck.IsChecked == true;
        _settings.AutoIndexRemovableDrives = AutoIndexUsbCheck.IsChecked == true;

        _settings.StartWithWindows = StartWithWindowsCheck.IsChecked == true;
        _settings.ShowTrayIcon = ShowTrayCheck.IsChecked == true;
        _settings.MinimizeToTray = MinimizeToTrayCheck.IsChecked == true;
        _settings.CloseToTray = CloseToTrayCheck.IsChecked == true;

        bool prevHkEnable = _settings.EnableGlobalHotKey;
        uint prevHkMod = _settings.HotKeyModifiers;
        uint prevHkVk = _settings.HotKeyVirtualKey;

        _settings.EnableGlobalHotKey = EnableHotKeyCheck.IsChecked == true;
        _settings.HotKeyModifiers = _capturedModifiers;
        _settings.HotKeyVirtualKey = _capturedVk;

        HotKeyChanged = prevHkEnable != _settings.EnableGlobalHotKey ||
                        prevHkMod != _settings.HotKeyModifiers ||
                        prevHkVk != _settings.HotKeyVirtualKey;

        if (MaxResultsCombo.SelectedItem is ComboBoxItem maxItem &&
            int.TryParse(maxItem.Tag?.ToString(), out int maxVal))
        {
            _settings.MaxResultsDisplay = maxVal;
        }

        if (ThemeCombo.SelectedItem is ComboBoxItem themeItem &&
            Enum.TryParse<ThemePreference>(themeItem.Tag?.ToString(), out var chosenTheme))
        {
            _settings.Theme = chosenTheme;
        }
        ThemeChanged = prevTheme != _settings.Theme;

        _settings.ExcludedFixedDrives.Clear();
        foreach (var kvp in _driveCheckBoxes)
        {
            if (kvp.Value.IsChecked != true)
                _settings.ExcludedFixedDrives.Add(kvp.Key);
        }

        var newExcluded = new HashSet<char>(_settings.ExcludedFixedDrives);
        DrivesSelectionChanged = !prevExcluded.SetEquals(newExcluded) ||
                                 (!prevCalcSizes && _settings.CalculateFolderSizes);

        if (prevStartup != _settings.StartWithWindows)
        {
            StartupTaskHelper.SetStartup(_settings.StartWithWindows, _indexManager.IsAdministrator);
        }

        _settings.Save();
        DialogResult = true;
    }
}
