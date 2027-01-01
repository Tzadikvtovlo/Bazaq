using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Bazaq.Helpers;
using Bazaq.Indexing;
using Bazaq.Models;
using Bazaq.Native;
using CheckBox = System.Windows.Controls.CheckBox;
using WinForms = System.Windows.Forms;

namespace Bazaq.UI;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly DriveIndexManager _indexManager;
    private readonly Dictionary<char, CheckBox> _driveCheckBoxes = new();
    private readonly ObservableCollection<ExcludedFolderItemView> _excludedItems = new();

    private sealed class ExcludedFolderItemView : INotifyPropertyChanged
    {
        private bool _isEnabled;
        private readonly Action _onToggle;

        public string Path { get; }

        public bool IsEnabled
        {
            get => _isEnabled;
            set
            {
                if (_isEnabled != value)
                {
                    _isEnabled = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled)));
                    _onToggle();
                }
            }
        }

        public ExcludedFolderItemView(string path, bool isEnabled, Action onToggle)
        {
            Path = path;
            _isEnabled = isEnabled;
            _onToggle = onToggle;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private uint _capturedModifiers;
    private uint _capturedVk;
    private bool _initialElevatedTaskPresent;
    private bool _initialStartAsAdmin;

    public bool DrivesSelectionChanged { get; private set; }
    public bool WatchSettingChanged { get; private set; }
    public bool HotKeyChanged { get; private set; }
    public bool ThemeChanged { get; private set; }

    private double _targetScrollOffset;
    private bool _isSmoothScrolling;

    public SettingsWindow(AppSettings settings, DriveIndexManager indexManager)
    {
        InitializeComponent();
        _settings = settings;
        _indexManager = indexManager;

        _capturedModifiers = settings.HotKeyModifiers;
        _capturedVk = settings.HotKeyVirtualKey;

        VersionText.Text = $"בזק {UpdateChecker.CurrentVersionDisplay}";
        LoadSettingsToUi();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ThemeManager.ApplyWindowChrome(this);

        var wa = SystemParameters.WorkArea;
        if (wa.Width > 0 && wa.Height > 0)
        {
            if (Width > wa.Width * 0.94) Width = Math.Max(MinWidth, wa.Width * 0.94);
            if (Height > wa.Height * 0.90) Height = Math.Max(MinHeight, wa.Height * 0.90);
        }
        Loaded += (_, _) => ClampToWorkArea();
    }

    private void ClampToWorkArea()
    {
        var wa = SystemParameters.WorkArea;
        if (wa.Width <= 0 || wa.Height <= 0) return;

        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : Height;
        double margin = 8;

        if (Left + w > wa.Right - margin)
            Left = Math.Max(wa.Left + margin, wa.Right - w - margin);
        if (Left < wa.Left + margin)
            Left = wa.Left + margin;

        if (Top + h > wa.Bottom - margin)
            Top = Math.Max(wa.Top + margin, wa.Bottom - h - margin);
        if (Top < wa.Top + margin)
            Top = wa.Top + margin;
    }

    private void LoadSettingsToUi()
    {
        SearchAsYouTypeCheck.IsChecked = _settings.SearchAsYouType;
        ClearWhenEmptyCheck.IsChecked = _settings.ClearResultsWhenEmpty;
        IgnoreHiddenCheck.IsChecked = _settings.IgnoreHiddenItems;
        IgnoreShortcutsCheck.IsChecked = _settings.IgnoreShortcuts;
        CalcFolderSizesCheck.IsChecked = _settings.CalculateFolderSizes;
        WatchNtfsCheck.IsChecked = _settings.WatchFixedNtfsDrives;
        EnableIndexCacheCheck.IsChecked = _settings.EnableIndexCache;
        UpdateClearCacheButtonLabel();
        AutoIndexUsbCheck.IsChecked = _settings.AutoIndexRemovableDrives;

        _initialElevatedTaskPresent = StartupTaskHelper.IsElevatedStartupTaskPresent();
        _initialStartAsAdmin = _settings.StartAsAdministratorOnStartup || (_settings.StartWithWindows && _initialElevatedTaskPresent);

        StartWithWindowsCheck.IsChecked = _settings.StartWithWindows;
        StartMinimizedCheck.IsChecked = _settings.StartMinimizedOnStartup;
        StartAsAdminCheck.IsChecked = _initialStartAsAdmin;
        UpdateStartupSubOptionsState();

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
        foreach (var di in DriveInfo.GetDrives().Where(d =>
            d.IsReady &&
            d.DriveType == DriveType.Fixed &&
            !Bazaq.Indexing.SafeEjectHelper.IsUsbOrRemovableDrive(char.ToUpperInvariant(d.Name[0]), d.DriveType)))
        {
            char ltr = char.ToUpperInvariant(di.Name[0]);
            string volLabel = string.Empty;
            try { volLabel = di.VolumeLabel?.Trim() ?? string.Empty; } catch { }

            var labelPanel = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            var letterBadge = new Border
            {
                Background = (System.Windows.Media.Brush)FindResource("BgSurfaceAlt"),
                BorderBrush = (System.Windows.Media.Brush)FindResource("BorderSubtle"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = $"{ltr}:",
                    FontSize = 11.5,
                    FontWeight = FontWeights.Bold,
                    FlowDirection = System.Windows.FlowDirection.LeftToRight,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            labelPanel.Children.Add(letterBadge);

            bool hasVol = !string.IsNullOrEmpty(volLabel);
            labelPanel.Children.Add(new TextBlock
            {
                Text = hasVol ? volLabel : "דיסק מקומי",
                Foreground = (System.Windows.Media.Brush)FindResource("TextPrimary"),
                FontWeight = FontWeights.Medium,
                FlowDirection = !hasVol || SmartNameFlowDirectionConverter.ContainsHebrew(volLabel)
                    ? System.Windows.FlowDirection.RightToLeft
                    : System.Windows.FlowDirection.LeftToRight,
                VerticalAlignment = VerticalAlignment.Center
            });

            var cb = new CheckBox
            {
                Content = labelPanel,
                IsChecked = !_settings.ExcludedFixedDrives.Contains(ltr),
                Margin = new Thickness(0, 0, 18, 6),
                Foreground = (System.Windows.Media.Brush)FindResource("TextPrimary")
            };
            _driveCheckBoxes[ltr] = cb;
            FixedDrivesPanel.Children.Add(cb);
        }

        _excludedItems.Clear();
        foreach (var rule in _settings.ExcludedFolderRules)
        {
            string norm = (rule.Path ?? string.Empty).Trim().TrimEnd('\\');
            if (!string.IsNullOrEmpty(norm) && !_excludedItems.Any(x => x.Path.Equals(norm, StringComparison.OrdinalIgnoreCase)))
                _excludedItems.Add(new ExcludedFolderItemView(norm, rule.IsEnabled, UpdateExclusionsUiState));
        }
        if (_excludedItems.Count == 0)
        {
            foreach (string folder in _settings.ExcludedFolders)
            {
                string norm = (folder ?? string.Empty).Trim().TrimEnd('\\');
                if (!string.IsNullOrEmpty(norm) && !_excludedItems.Any(x => x.Path.Equals(norm, StringComparison.OrdinalIgnoreCase)))
                    _excludedItems.Add(new ExcludedFolderItemView(norm, true, UpdateExclusionsUiState));
            }
        }
        ExcludedFoldersList.ItemsSource = _excludedItems;
        PauseAllExclusionsCheck.IsChecked = _settings.PauseAllExcludedFolders;
        UpdateExclusionsUiState();
    }

    private void StartWithWindowsCheck_Changed(object sender, RoutedEventArgs e)
    {
        UpdateStartupSubOptionsState();
    }

    private void SettingsScrollViewer_ManipulationBoundaryFeedback(object? sender, ManipulationBoundaryFeedbackEventArgs e)
    {
        e.Handled = true;
    }

    private void SettingsScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!_isSmoothScrolling)
            _targetScrollOffset = SettingsScrollViewer.VerticalOffset;
    }

    private void SettingsScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0) return;

        // Allow inner ExcludedFoldersList to scroll if hovered and overflowed
        if (e.OriginalSource is DependencyObject dep)
        {
            DependencyObject? cur = dep;
            while (cur is not null && cur != SettingsScrollViewer)
            {
                if (cur == ExcludedFoldersList && ExcludedFoldersList.Items.Count > 4)
                    return;
                cur = VisualTreeHelper.GetParent(cur);
            }
        }

        e.Handled = true;
        double maxOffset = SettingsScrollViewer.ScrollableHeight;
        if (maxOffset <= 0) return;

        if (!_isSmoothScrolling)
            _targetScrollOffset = SettingsScrollViewer.VerticalOffset;

        _targetScrollOffset = Math.Clamp(_targetScrollOffset - (e.Delta * 0.6), 0, maxOffset);

        if (!_isSmoothScrolling)
        {
            _isSmoothScrolling = true;
            CompositionTarget.Rendering += OnSmoothScrollFrame;
        }
    }

    private void OnSmoothScrollFrame(object? sender, EventArgs e)
    {
        double current = SettingsScrollViewer.VerticalOffset;
        double diff = _targetScrollOffset - current;
        if (Math.Abs(diff) <= 0.45)
        {
            SettingsScrollViewer.ScrollToVerticalOffset(_targetScrollOffset);
            CompositionTarget.Rendering -= OnSmoothScrollFrame;
            _isSmoothScrolling = false;
            return;
        }

        SettingsScrollViewer.ScrollToVerticalOffset(current + (diff * 0.34));
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_isSmoothScrolling)
        {
            CompositionTarget.Rendering -= OnSmoothScrollFrame;
            _isSmoothScrolling = false;
        }
        base.OnClosed(e);
    }

    private void UpdateStartupSubOptionsState()
    {
        bool enabled = StartWithWindowsCheck.IsChecked == true;
        if (StartMinimizedCheck is not null)
            StartMinimizedCheck.IsEnabled = enabled;
        if (StartAsAdminCheck is not null)
            StartAsAdminCheck.IsEnabled = enabled;
    }

    private void AddExcludedFolder_Click(object sender, RoutedEventArgs e)
    {
        using var fbd = new WinForms.FolderBrowserDialog
        {
            Description = "בחר תיקייה להחרגה מסריקה ומחיפוש",
            UseDescriptionForTitle = true
        };
        if (fbd.ShowDialog() == WinForms.DialogResult.OK && !string.IsNullOrWhiteSpace(fbd.SelectedPath))
        {
            string normalized = fbd.SelectedPath.Trim().TrimEnd('\\');
            if (!_excludedItems.Any(x => x.Path.Equals(normalized, StringComparison.OrdinalIgnoreCase)))
            {
                _excludedItems.Add(new ExcludedFolderItemView(normalized, true, UpdateExclusionsUiState));
                UpdateExclusionsUiState();
            }
        }
    }

    private void RemoveExcludedFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ExcludedFoldersList.SelectedItem is ExcludedFolderItemView selected)
        {
            _excludedItems.Remove(selected);
            UpdateExclusionsUiState();
        }
    }

    private void RemoveSingleExcludedFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is ExcludedFolderItemView item)
        {
            _excludedItems.Remove(item);
            UpdateExclusionsUiState();
        }
    }

    private void PauseAllExclusionsCheck_Changed(object sender, RoutedEventArgs e)
    {
        UpdateExclusionsUiState();
    }

    private void UpdateExclusionsUiState()
    {
        if (ExcludedSummaryText is null || ExclusionsPausedNotice is null) return;
        bool pauseAll = PauseAllExclusionsCheck.IsChecked == true;
        ExclusionsPausedNotice.Visibility = pauseAll ? Visibility.Visible : Visibility.Collapsed;
        ExcludedFoldersList.Opacity = pauseAll ? 0.58 : 1.0;

        int total = _excludedItems.Count;
        if (total == 0)
        {
            ExcludedSummaryText.Text = "אין תיקיות מוחרגות";
            return;
        }
        if (pauseAll)
        {
            ExcludedSummaryText.Text = $"{total} מושהות זמנית";
            return;
        }

        int active = _excludedItems.Count(x => x.IsEnabled);
        int paused = total - active;
        ExcludedSummaryText.Text = paused > 0
            ? $"{active} פעילות • {paused} מושהות"
            : $"{active} פעילות";
    }

    private void UpdateClearCacheButtonLabel()
    {
        long bytes = IndexCacheManager.GetTotalCacheSizeBytes();
        ClearCacheBtn.Content = bytes > 0
            ? $"נקה מטמון ({FileEntry.FormatSize(bytes)})"
            : "נקה מטמון";
        ClearCacheBtn.IsEnabled = bytes > 0;
    }

    private void ClearCacheButton_Click(object sender, RoutedEventArgs e)
    {
        IndexCacheManager.ClearAll();
        UpdateClearCacheButtonLabel();
    }

    private async void CheckUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdatesBtn.IsEnabled = false;
        try
        {
            await UpdateChecker.CheckForUpdatesInteractiveAsync(this);
        }
        finally
        {
            CheckUpdatesBtn.IsEnabled = true;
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

        if (mods == 0) return;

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
        bool prevStartMin = _settings.StartMinimizedOnStartup;
        bool prevCalcSizes = _settings.CalculateFolderSizes;
        bool prevWatch = _settings.WatchFixedNtfsDrives;
        var prevExcludedDrives = new HashSet<char>(_settings.ExcludedFixedDrives);
        var prevTheme = _settings.Theme;

        _settings.SearchAsYouType = SearchAsYouTypeCheck.IsChecked == true;
        _settings.ClearResultsWhenEmpty = ClearWhenEmptyCheck.IsChecked == true;
        _settings.IgnoreHiddenItems = IgnoreHiddenCheck.IsChecked == true;
        _settings.IgnoreShortcuts = IgnoreShortcutsCheck.IsChecked == true;
        _settings.CalculateFolderSizes = CalcFolderSizesCheck.IsChecked == true;
        _settings.WatchFixedNtfsDrives = WatchNtfsCheck.IsChecked == true;
        bool prevCache = _settings.EnableIndexCache;
        _settings.EnableIndexCache = EnableIndexCacheCheck.IsChecked == true;
        if (prevCache && !_settings.EnableIndexCache)
            IndexCacheManager.ClearAll();
        _settings.AutoIndexRemovableDrives = AutoIndexUsbCheck.IsChecked == true;

        _settings.StartWithWindows = StartWithWindowsCheck.IsChecked == true;
        _settings.StartMinimizedOnStartup = StartMinimizedCheck.IsChecked == true;
        _settings.StartAsAdministratorOnStartup = StartAsAdminCheck.IsChecked == true;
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

        _settings.PauseAllExcludedFolders = PauseAllExclusionsCheck.IsChecked == true;
        _settings.ExcludedFolderRules.Clear();
        foreach (var item in _excludedItems)
        {
            _settings.ExcludedFolderRules.Add(new ExcludedFolderRule
            {
                Path = item.Path,
                IsEnabled = item.IsEnabled
            });
        }

        var newExcludedDrives = new HashSet<char>(_settings.ExcludedFixedDrives);

        WatchSettingChanged = prevWatch != _settings.WatchFixedNtfsDrives;
        DrivesSelectionChanged = !prevExcludedDrives.SetEquals(newExcludedDrives) ||
                                 (!prevCalcSizes && _settings.CalculateFolderSizes);

        bool startupChanged =
            prevStartup != _settings.StartWithWindows ||
            prevStartMin != _settings.StartMinimizedOnStartup ||
            _initialStartAsAdmin != _settings.StartAsAdministratorOnStartup ||
            (_settings.StartWithWindows && _settings.StartAsAdministratorOnStartup != _initialElevatedTaskPresent) ||
            (!_settings.StartWithWindows && _initialElevatedTaskPresent);

        if (startupChanged)
        {
            var startupResult = StartupTaskHelper.SetStartup(
                _settings.StartWithWindows,
                _settings.StartMinimizedOnStartup,
                _settings.StartAsAdministratorOnStartup,
                _indexManager.IsAdministrator);

            if (!startupResult.Success)
            {
                if (_settings.StartWithWindows && _settings.StartAsAdministratorOnStartup)
                {
                    _settings.StartAsAdministratorOnStartup = false;
                    var fallbackResult = StartupTaskHelper.SetStartup(
                        _settings.StartWithWindows,
                        _settings.StartMinimizedOnStartup,
                        startAsAdmin: false,
                        _indexManager.IsAdministrator);

                    string msg = startupResult.UserCancelled
                        ? (fallbackResult.Success
                            ? "לא ניתנה הרשאת מנהל (UAC), ולכן ההפעלה האוטומטית הוגדרה במצב רגיל (ללא הרשאות מנהל)."
                            : $"לא ניתנה הרשאת מנהל (UAC): {startupResult.ErrorMessage}")
                        : $"הגדרת ההפעלה כמנהל נכשלה:\n{startupResult.ErrorMessage}";

                    System.Windows.MessageBox.Show(
                        this,
                        msg,
                        "הגדרת הפעלה כמנהל",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    if (!fallbackResult.Success)
                        _settings.StartWithWindows = prevStartup;
                }
                else
                {
                    if (_initialElevatedTaskPresent)
                    {
                        _settings.StartWithWindows = true;
                        _settings.StartAsAdministratorOnStartup = true;
                    }
                    System.Windows.MessageBox.Show(
                        this,
                        $"עדכון הגדרת ההפעלה האוטומטית נכשל:\n{startupResult.ErrorMessage}",
                        "הגדרות הפעלה",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
        }

        _settings.Save();
        DialogResult = true;
    }
}
