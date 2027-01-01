using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Bazaq.Helpers;
using Bazaq.Indexing;
using Bazaq.Models;
using Bazaq.Native;
using Bazaq.Search;
using Microsoft.VisualBasic.FileIO;
using Clipboard = System.Windows.Clipboard;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;
using DragDrop = System.Windows.DragDrop;
using DragDropEffects = System.Windows.DragDropEffects;
using FlowDir = System.Windows.FlowDirection;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListViewItem = System.Windows.Controls.ListViewItem;
using MessageBox = System.Windows.MessageBox;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using WinForms = System.Windows.Forms;

namespace Bazaq.UI;

public partial class MainWindow : Window
{
    private const int HotKeyId = 9001;

    private readonly App _app;
    private readonly AppSettings _settings;
    private readonly DriveIndexManager _indexManager;

    private HwndSource? _hwndSource;
    private CancellationTokenSource? _searchDebounceCts;
    private CancellationTokenSource? _searchRunCts;

    private char _driveFilter = '\0';
    private SortColumn _sortColumn = SortColumn.Name;
    private bool _sortAscending = true;
    private char _pendingBannerDriveLetter = '\0';
    private bool _allowRealClose;
    private bool _suppressInputEvents;

    private readonly object _cacheLock = new();
    private string? _cachedFilterSignature;
    private FileEntry[]? _cachedAllMatches;
    private long _indexGeneration;

    private int _lastTotalMatches = -1;
    private Point _dragStartPoint;
    private bool _isDragging;
    private ViewBase? _detailsView;
    private ItemsPanelTemplate? _defaultItemsPanel;
    private Style? _listItemContainerStyle;
    private ScrollViewer? _resultsScrollViewer;

    public MainWindow(App app, AppSettings settings, DriveIndexManager indexManager)
    {
        InitializeComponent();

        _app = app;
        _settings = settings;
        _indexManager = indexManager;

        if (settings.WindowWidth >= 520) Width = settings.WindowWidth;
        if (settings.WindowHeight >= 360) Height = settings.WindowHeight;

        DrivesItemsControl.ItemsSource = _indexManager.Drives;

        ElevateButton.Visibility = _indexManager.IsAdministrator ? Visibility.Collapsed : Visibility.Visible;
        UpdateModeBadge();

        _detailsView = ResultsListView.View;
        _defaultItemsPanel = ResultsListView.ItemsPanel;
        _listItemContainerStyle = ResultsListView.ItemContainerStyle;

        _suppressInputEvents = true;
        SubdirsToggle.IsChecked = _settings.IncludeSubdirectories;
        IgnoreHiddenToggle.IsChecked = _settings.IgnoreHiddenItems;
        IgnoreShortcutsToggle.IsChecked = _settings.IgnoreShortcuts;
        CompactModeToggle.IsChecked = _settings.CompactFilters;
        GridViewModeBtn.IsChecked = _settings.ViewMode == ResultsViewMode.Grid;
        ListViewModeBtn.IsChecked = _settings.ViewMode != ResultsViewMode.Grid;
        _suppressInputEvents = false;
        ApplyCompactMode(_settings.CompactFilters);
        ApplyViewMode(_settings.ViewMode);
        SyncGridSortUi();
        UpdateThemeButtonUi();
        UpdateSearchModeUi();

        _indexManager.IndexUpdated += OnIndexUpdated;
        _indexManager.MetadataEnriched += OnMetadataEnriched;
        _indexManager.RemovableDriveArrived += OnRemovableDriveArrived;
        _indexManager.StatusMessage += OnStatusMessage;

        Loaded += (_, _) => FocusSearchBox();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var helper = new WindowInteropHelper(this);
        _hwndSource = HwndSource.FromHwnd(helper.Handle);
        _hwndSource?.AddHook(WndProc);
        ThemeManager.ApplyWindowChrome(this);
        RegisterConfiguredHotKey();
        double scaleX = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int iconPx = Math.Clamp((int)Math.Round(48.0 * (scaleX > 0.1 ? scaleX : 1.0)), 32, 192);
        ShellIconHelper.PrewarmCommonExtensionsAsync(iconPx);
    }

    private void RegisterConfiguredHotKey()
    {
        if (_hwndSource is null) return;
        Win32Native.UnregisterHotKey(_hwndSource.Handle, HotKeyId);

        if (_settings.EnableGlobalHotKey && _settings.HotKeyModifiers != 0 && _settings.HotKeyVirtualKey != 0)
        {
            Win32Native.RegisterHotKey(
                _hwndSource.Handle,
                HotKeyId,
                _settings.HotKeyModifiers | Win32Native.MOD_NOREPEAT,
                _settings.HotKeyVirtualKey);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32Native.WM_HOTKEY && wParam.ToInt32() == HotKeyId)
        {
            if (IsVisible && IsActive)
            {
                if (_settings.MinimizeToTray && _settings.ShowTrayIcon)
                    Hide();
                else
                    WindowState = WindowState.Minimized;
            }
            else
            {
                _app.ShowMainWindow();
            }
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == Win32Native.WM_DEVICECHANGE)
        {
            int evt = wParam.ToInt32();
            if (evt == Win32Native.DBT_DEVNODES_CHANGED)
            {
                Dispatcher.BeginInvoke(() => _indexManager.HandleTopologyChanged());
            }
            else if (lParam != IntPtr.Zero &&
                (evt == Win32Native.DBT_DEVICEARRIVAL ||
                 evt == Win32Native.DBT_DEVICEQUERYREMOVE ||
                 evt == Win32Native.DBT_DEVICEREMOVEPENDING ||
                 evt == Win32Native.DBT_DEVICEREMOVECOMPLETE))
            {
                var hdr = Marshal.PtrToStructure<Win32Native.DEV_BROADCAST_HDR>(lParam);
                if (hdr.dbch_devicetype == Win32Native.DBT_DEVTYP_VOLUME)
                {
                    var vol = Marshal.PtrToStructure<Win32Native.DEV_BROADCAST_VOLUME>(lParam);
                    foreach (char letter in DecodeDriveLetters(vol.dbcv_unitmask))
                    {
                        if (evt == Win32Native.DBT_DEVICEQUERYREMOVE || evt == Win32Native.DBT_DEVICEREMOVEPENDING)
                        {
                            _indexManager.HandleDeviceQueryRemove(letter);
                            if (_pendingBannerDriveLetter == letter)
                                UsbBanner.Visibility = Visibility.Collapsed;
                            handled = true;
                            return new IntPtr(1);
                        }
                        else if (evt == Win32Native.DBT_DEVICEARRIVAL)
                        {
                            Dispatcher.BeginInvoke(() => _indexManager.HandleDeviceArrival(letter));
                        }
                        else if (evt == Win32Native.DBT_DEVICEREMOVECOMPLETE)
                        {
                            Dispatcher.BeginInvoke(() =>
                            {
                                if (_pendingBannerDriveLetter == letter)
                                    UsbBanner.Visibility = Visibility.Collapsed;
                                if (_driveFilter == letter)
                                    SetDriveFilter('\0');
                                _indexManager.HandleDeviceRemoveComplete(letter);
                            });
                        }
                    }
                }
                else if (evt == Win32Native.DBT_DEVICEARRIVAL)
                {
                    Dispatcher.BeginInvoke(() => _indexManager.HandleTopologyChanged());
                }
            }
        }

        return IntPtr.Zero;
    }

    private static IEnumerable<char> DecodeDriveLetters(uint unitMask)
    {
        for (int i = 0; i < 26; i++)
        {
            if ((unitMask & (1u << i)) != 0)
                yield return (char)('A' + i);
        }
    }

    private void InvalidateFilterCache()
    {
        Interlocked.Increment(ref _indexGeneration);
        lock (_cacheLock)
        {
            _cachedFilterSignature = null;
            _cachedAllMatches = null;
        }
    }

    private void OnIndexUpdated()
    {
        InvalidateFilterCache();
        Dispatcher.BeginInvoke(() =>
        {
            var q = BuildSearchQuery();
            if (q.ClearWhenEmpty && q.IsEffectivelyEmpty)
                UpdateIdleStatus();
            else
                ScheduleSearch(immediate: false, backgroundRefresh: true);
        });
    }

    private void OnMetadataEnriched()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (ResultsListView.ItemsSource is FileEntry[] arr && arr.Length > 0)
            {
                if (_sortColumn is SortColumn.Size or SortColumn.DateModified || SizeOpCombo.SelectedIndex > 0)
                {
                    InvalidateFilterCache();
                    ScheduleSearch(immediate: true);
                }
                else
                {
                    ResultsListView.Items.Refresh();
                }
            }
        });
    }

    private void OnStatusMessage(string msg)
    {
        Dispatcher.BeginInvoke(() => StatusTextBlock.Text = msg);
    }

    private void OnRemovableDriveArrived(DriveStatusInfo drv)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _pendingBannerDriveLetter = drv.Letter;
            UsbBannerText.Text = $"זוהה כונן חדש {drv.DisplayTitle} — מוכן לסריקה מהירה ולחיפוש";
            UsbBanner.Visibility = Visibility.Visible;
            if (!IsVisible || WindowState == WindowState.Minimized)
            {
                _app.TrayManager?.ShowBriefPushNotification(
                    "זוהה כונן חיצוני",
                    $"הכונן {drv.DisplayTitle} חובר — לחץ לפתיחת בזק לסריקה מהירה",
                    4000);
            }
        });
    }

    public void FocusSearchBox()
    {
        NameQueryBox.Focus();
        NameQueryBox.SelectAll();
    }

    public void ForceClose()
    {
        _allowRealClose = true;
        Close();
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState == WindowState.Minimized && _settings.MinimizeToTray && _settings.ShowTrayIcon)
            Hide();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _settings.WindowWidth = Width;
        _settings.WindowHeight = Height;

        if (!_allowRealClose && _settings.CloseToTray && _settings.ShowTrayIcon)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        if (_hwndSource is not null)
        {
            Win32Native.UnregisterHotKey(_hwndSource.Handle, HotKeyId);
            _hwndSource.RemoveHook(WndProc);
        }

        if (!_allowRealClose)
        {
            base.OnClosing(e);
            _app.ExitApplication();
            return;
        }

        base.OnClosing(e);
    }

    private void UpdateModeBadge()
    {
        string baseMode = _indexManager.IsAdministrator
            ? "מצב מנהל • NTFS MFT חי"
            : (_settings.WatchFixedNtfsDrives
                ? "מצב רגיל • מעקב בזמן אמת"
                : "מצב רגיל • סריקה מהירה");

        if (_settings.PauseAllExcludedFolders && _settings.ExcludedFolderRules.Count > 0)
            ModeBadgeText.Text = $"{baseMode} • החרגות מושהות";
        else
            ModeBadgeText.Text = baseMode;
    }

    private void CompactModeToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressInputEvents || !IsLoaded) return;
        bool compact = CompactModeToggle.IsChecked == true;
        _settings.CompactFilters = compact;
        _settings.Save();
        ApplyCompactMode(compact);
    }

    private void ApplyCompactMode(bool compact)
    {
        var vis = compact ? Visibility.Collapsed : Visibility.Visible;
        PathFilterPanel.Visibility = vis;
        AdvancedFilterPanel.Visibility = vis;
        PathSpacerRow.Height = compact ? new GridLength(0) : new GridLength(8);
        AdvancedSpacerRow.Height = compact ? new GridLength(0) : new GridLength(8);
        if (CompactIconCollapse is not null && CompactIconExpand is not null)
        {
            CompactIconCollapse.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            CompactIconExpand.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        }
        CompactModeToggle.ToolTip = compact
            ? "הצג את כל שורות הסינון (Ctrl+K)"
            : "צמצם והסתר שורות סינון נוספות (Ctrl+K)";
    }

    private void ViewModeRadio_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressInputEvents || !IsLoaded) return;
        var mode = GridViewModeBtn.IsChecked == true ? ResultsViewMode.Grid : ResultsViewMode.List;
        if (_settings.ViewMode == mode) return;
        _settings.ViewMode = mode;
        _settings.Save();
        ApplyViewMode(mode);
    }

    private void ApplyViewMode(ResultsViewMode mode)
    {
        _resultsScrollViewer = null;
        if (mode == ResultsViewMode.Grid)
        {
            ResultsListView.View = null;
            ResultsListView.ItemsPanel = (ItemsPanelTemplate)FindResource("TileItemsPanel");
            ResultsListView.ItemTemplate = (DataTemplate)FindResource("TileItemTemplate");
            ResultsListView.ItemContainerStyle = (Style)FindResource("TileItemContainerStyle");
            GridSortPanel.Visibility = Visibility.Visible;
        }
        else
        {
            ResultsListView.View = _detailsView;
            ResultsListView.ItemTemplate = null;
            ResultsListView.ItemsPanel = _defaultItemsPanel;
            ResultsListView.ItemContainerStyle = _listItemContainerStyle;
            GridSortPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void SyncGridSortUi()
    {
        _suppressInputEvents = true;
        foreach (ComboBoxItem item in GridSortCombo.Items)
        {
            if (Enum.TryParse<SortColumn>(item.Tag?.ToString(), out var c) && c == _sortColumn)
            {
                GridSortCombo.SelectedItem = item;
                break;
            }
        }
        GridSortDirBtn.Content = _sortAscending ? "↑" : "↓";
        _suppressInputEvents = false;
    }

    private void GridSortCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressInputEvents || !IsLoaded) return;
        if (GridSortCombo.SelectedItem is ComboBoxItem item &&
            Enum.TryParse<SortColumn>(item.Tag?.ToString(), out var col) &&
            col != _sortColumn)
        {
            _sortColumn = col;
            _sortAscending = col is not (SortColumn.Size or SortColumn.DateModified);
            SyncGridSortUi();
            ScheduleSearch(immediate: true, sortOnly: true);
        }
    }

    private void GridSortDirBtn_Click(object sender, RoutedEventArgs e)
    {
        _sortAscending = !_sortAscending;
        SyncGridSortUi();
        ScheduleSearch(immediate: true, sortOnly: true);
    }

    private void TileItem_ToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is FileEntry entry)
            fe.ToolTip = entry.FullPath;
    }

    private void UpdateSearchModeUi()
    {
        SearchNowButton.Visibility = _settings.SearchAsYouType ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateIdleStatus()
    {
        int total = _indexManager.TotalIndexedCount;
        int shown = ResultsListView.ItemsSource is FileEntry[] arr ? arr.Length : 0;
        if (shown > 0)
            StatusTextBlock.Text = $"מוצגות {shown:N0} תוצאות מתוך {total:N0} פריטים מאונדקסים";
        else
            StatusTextBlock.Text = $"מוכן • {total:N0} פריטים מאונדקסים";
    }

    // --- Search Execution ---

    private void NameQueryBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateNameQueryDirection();
        if (_suppressInputEvents) return;
        if (_settings.SearchAsYouType)
            ScheduleSearch(immediate: false);
    }

    private void UpdateNameQueryDirection()
    {
        string text = NameQueryBox.Text;
        if (string.IsNullOrEmpty(text) || SmartNameFlowDirectionConverter.ContainsHebrew(text))
        {
            if (NameQueryBox.FlowDirection != FlowDir.RightToLeft)
                NameQueryBox.FlowDirection = FlowDir.RightToLeft;
            if (NameQueryBox.TextAlignment != TextAlignment.Left)
                NameQueryBox.TextAlignment = TextAlignment.Left;
        }
        else
        {
            if (NameQueryBox.FlowDirection != FlowDir.LeftToRight)
                NameQueryBox.FlowDirection = FlowDir.LeftToRight;
            if (NameQueryBox.TextAlignment != TextAlignment.Right)
                NameQueryBox.TextAlignment = TextAlignment.Right;
        }
    }

    private void SearchInput_Changed(object sender, TextChangedEventArgs e)
    {
        if (_suppressInputEvents) return;
        if (_settings.SearchAsYouType)
            ScheduleSearch(immediate: false);
    }

    private void SearchCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressInputEvents || !IsLoaded) return;
        if (_settings.SearchAsYouType)
            ScheduleSearch(immediate: true);
    }

    private void OptionToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressInputEvents || !IsLoaded) return;
        _settings.IncludeSubdirectories = SubdirsToggle.IsChecked == true;
        _settings.IgnoreHiddenItems = IgnoreHiddenToggle.IsChecked == true;
        _settings.IgnoreShortcuts = IgnoreShortcutsToggle.IsChecked == true;
        _settings.Save();
        ScheduleSearch(immediate: true);
    }

    private void SearchInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ScheduleSearch(immediate: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Down && ResultsListView.Items.Count > 0)
        {
            ResultsListView.SelectedIndex = 0;
            ResultsListView.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ClearAllFilters();
            e.Handled = true;
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);

        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            FocusSearchBox();
            e.Handled = true;
        }
        else if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control)
        {
            PathQueryBox.Focus();
            PathQueryBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.F1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            OpenWildcardHelpDialog();
            e.Handled = true;
        }
        else if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None)
        {
            RefreshAllButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.G && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (GridViewModeBtn.IsChecked == true)
                ListViewModeBtn.IsChecked = true;
            else
                GridViewModeBtn.IsChecked = true;
            e.Handled = true;
        }
        else if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
        {
            CompactModeToggle.IsChecked = !(CompactModeToggle.IsChecked == true);
            e.Handled = true;
        }
        else if (e.Key == Key.T && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ThemeToggleButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SettingsButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.R && Keyboard.Modifiers == ModifierKeys.Control)
        {
            NameRegexToggle.IsChecked = !(NameRegexToggle.IsChecked == true);
            e.Handled = true;
        }
        else if (e.Key == Key.M && Keyboard.Modifiers == ModifierKeys.Control)
        {
            NameCaseToggle.IsChecked = !(NameCaseToggle.IsChecked == true);
            e.Handled = true;
        }
        else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
        {
            BrowseFolderButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.H && Keyboard.Modifiers == ModifierKeys.Control)
        {
            IgnoreHiddenToggle.IsChecked = !(IgnoreHiddenToggle.IsChecked == true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            ClearAllFilters();
            e.Handled = true;
        }
    }

    private void WildcardHelpButton_Click(object sender, RoutedEventArgs e)
    {
        OpenWildcardHelpDialog();
    }

    private void OpenWildcardHelpDialog()
    {
        var dlg = new WildcardHelpDialog { Owner = this };
        dlg.ShowDialog();
    }

    private void SearchNowButton_Click(object sender, RoutedEventArgs e) => ScheduleSearch(immediate: true);

    private void ScheduleSearch(bool immediate, bool sortOnly = false, bool backgroundRefresh = false)
    {
        _searchDebounceCts?.Cancel();
        var debounceCts = new CancellationTokenSource();
        _searchDebounceCts = debounceCts;

        SearchQuery query = BuildSearchQuery();
        long gen = Interlocked.Read(ref _indexGeneration);
        string filterSig = BuildFilterSignature(query, gen);

        _ = Task.Run(async () =>
        {
            try
            {
                if (!immediate)
                {
                    int delayMs;
                    if (backgroundRefresh)
                    {
                        delayMs = 320;
                    }
                    else
                    {
                        string nt = query.NameText.Trim();
                        bool isBroad = string.IsNullOrEmpty(query.PathText) &&
                                       query.Category == FileCategoryFilter.All &&
                                       query.SizeOp == SizeFilterOperator.None &&
                                       (nt.Length == 1 || nt == "*" || nt == "*." || nt == "*.*");
                        delayMs = isBroad ? 110 : 15;
                    }
                    await Task.Delay(delayMs, debounceCts.Token).ConfigureAwait(false);
                }

                if (debounceCts.Token.IsCancellationRequested) return;

                _searchRunCts?.Cancel();
                var runCts = new CancellationTokenSource();
                _searchRunCts = runCts;

                FileEntry[]? cached = null;
                lock (_cacheLock)
                {
                    if (_cachedFilterSignature == filterSig && _cachedAllMatches is not null)
                        cached = _cachedAllMatches;
                }

                SearchResult res;
                if (cached is not null)
                {
                    var sw = Stopwatch.StartNew();
                    if ((query.SizeOp != SizeFilterOperator.None ||
                         query.SortBy == SortColumn.Size ||
                         query.SortBy == SortColumn.DateModified) &&
                        cached.Length <= 15_000)
                    {
                        NtfsMftScanner.EnrichEntriesOnDemand(cached, runCts.Token);
                    }
                    FileEntry[] sorted = SearchEngine.SortAndCap(cached, query.SortBy, query.SortAscending, query.MaxResults, runCts.Token);
                    sw.Stop();
                    res = new SearchResult
                    {
                        DisplayItems = sorted,
                        AllMatches = cached,
                        TotalMatches = cached.Length,
                        ElapsedMs = sw.ElapsedMilliseconds
                    };
                }
                else
                {
                    res = SearchEngine.Execute(_indexManager, query, runCts.Token);
                    if (string.IsNullOrEmpty(res.ErrorMessage))
                    {
                        lock (_cacheLock)
                        {
                            if (query.ClearWhenEmpty && query.IsEffectivelyEmpty)
                            {
                                _cachedFilterSignature = null;
                                _cachedAllMatches = null;
                            }
                            else if (Interlocked.Read(ref _indexGeneration) == gen)
                            {
                                _cachedFilterSignature = filterSig;
                                _cachedAllMatches = res.AllMatches;
                            }
                        }
                    }
                }

                if (runCts.Token.IsCancellationRequested) return;

                await Dispatcher.InvokeAsync(() =>
                {
                    if (backgroundRefresh &&
                        string.IsNullOrEmpty(res.ErrorMessage) &&
                        !(query.ClearWhenEmpty && query.IsEffectivelyEmpty) &&
                        _lastTotalMatches == res.TotalMatches &&
                        ResultsListView.ItemsSource is FileEntry[] prevItems &&
                        AreSameResultSequence(prevItems, res.DisplayItems))
                    {
                        return;
                    }

                    _lastTotalMatches = res.TotalMatches;
                    ResultsListView.ItemsSource = res.DisplayItems;

                    if (!string.IsNullOrEmpty(res.ErrorMessage))
                    {
                        StatusTextBlock.Text = res.ErrorMessage;
                    }
                    else if (query.ClearWhenEmpty && query.IsEffectivelyEmpty)
                    {
                        StatusTextBlock.Text = $"מוכן • {_indexManager.TotalIndexedCount:N0} פריטים מאונדקסים";
                    }
                    else if (res.TotalMatches > res.DisplayItems.Length)
                    {
                        StatusTextBlock.Text = $"נמצאו {res.TotalMatches:N0} התאמות (מוצגות {res.DisplayItems.Length:N0} ראשונות • {res.ElapsedMs} מ\"ש)";
                    }
                    else
                    {
                        string prefix = sortOnly ? "מוין: " : "נמצאו ";
                        StatusTextBlock.Text = $"{prefix}{res.TotalMatches:N0} תוצאות ({res.ElapsedMs} מ\"ש)";
                    }
                });
            }
            catch (OperationCanceledException)
            {
                // Superseded by newer search
            }
        });
    }

    private static bool AreSameResultSequence(FileEntry[] a, FileEntry[] b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (!ReferenceEquals(a[i], b[i]) &&
                !string.Equals(a[i].FullPath, b[i].FullPath, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        return true;
    }

    private static string BuildFilterSignature(SearchQuery q, long gen)
    {
        return string.Concat(
            gen.ToString(), "|",
            q.NameText, "|", q.NameRegex ? "1" : "0", q.NameCaseSensitive ? "1" : "0", "|",
            ((int)q.ItemType).ToString(), "|",
            q.PathText, "|", q.PathRegex ? "1" : "0", q.PathCaseSensitive ? "1" : "0",
            q.IncludeSubdirectories ? "1" : "0", q.IgnoreHidden ? "1" : "0", q.IgnoreShortcuts ? "1" : "0", "|",
            string.Join(";", q.ExcludedFolders), "|",
            ((int)q.SizeOp).ToString(), ":", q.SizeBytes.ToString(), "|",
            ((int)q.Category).ToString(), "|",
            q.DriveFilter, "|",
            q.ClearWhenEmpty ? "1" : "0");
    }

    private SearchQuery BuildSearchQuery()
    {
        var itemType = ItemTypeFilter.All;
        if (ItemTypeCombo.SelectedItem is ComboBoxItem itItem &&
            Enum.TryParse<ItemTypeFilter>(itItem.Tag?.ToString(), out var parsedType))
            itemType = parsedType;

        var sizeOp = SizeFilterOperator.None;
        if (SizeOpCombo.SelectedItem is ComboBoxItem soItem &&
            Enum.TryParse<SizeFilterOperator>(soItem.Tag?.ToString(), out var parsedOp))
            sizeOp = parsedOp;

        long sizeBytes = 0;
        if (sizeOp != SizeFilterOperator.None &&
            double.TryParse(SizeValueBox.Text.Trim(), out double rawNum) &&
            rawNum >= 0)
        {
            long multiplier = 1;
            if (SizeUnitCombo.SelectedItem is ComboBoxItem suItem &&
                long.TryParse(suItem.Tag?.ToString(), out long mult))
                multiplier = mult;

            sizeBytes = (long)(rawNum * multiplier);
        }
        else if (sizeOp != SizeFilterOperator.None && string.IsNullOrWhiteSpace(SizeValueBox.Text))
        {
            sizeOp = SizeFilterOperator.None;
        }

        var cat = FileCategoryFilter.All;
        if (CategoryCombo.SelectedItem is ComboBoxItem catItem &&
            Enum.TryParse<FileCategoryFilter>(catItem.Tag?.ToString(), out var parsedCat))
            cat = parsedCat;

        return new SearchQuery
        {
            NameText = NameQueryBox.Text,
            NameRegex = NameRegexToggle.IsChecked == true,
            NameCaseSensitive = NameCaseToggle.IsChecked == true,
            ItemType = itemType,
            PathText = PathQueryBox.Text,
            PathRegex = PathRegexToggle.IsChecked == true,
            PathCaseSensitive = PathCaseToggle.IsChecked == true,
            IncludeSubdirectories = SubdirsToggle.IsChecked == true,
            IgnoreHidden = IgnoreHiddenToggle.IsChecked == true,
            IgnoreShortcuts = IgnoreShortcutsToggle.IsChecked == true,
            ExcludedFolders = _settings.GetActiveExcludedFolders()
                .Select(f => f.Trim().TrimEnd('\\'))
                .Where(f => f.Length > 0)
                .ToArray(),
            SizeOp = sizeOp,
            SizeBytes = sizeBytes,
            Category = cat,
            DriveFilter = _driveFilter,
            SortBy = _sortColumn,
            SortAscending = _sortAscending,
            MaxResults = _settings.MaxResultsDisplay,
            ClearWhenEmpty = _settings.ClearResultsWhenEmpty
        };
    }

    // --- Header & Drive Actions ---

    private void DriveChip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is DriveStatusInfo drv)
        {
            SetDriveFilter(_driveFilter == drv.Letter ? '\0' : drv.Letter);
            ScheduleSearch(immediate: true);
        }
    }

    private void SetDriveFilter(char letter)
    {
        _driveFilter = letter;
        foreach (var d in _indexManager.Drives)
            d.IsSelectedFilter = d.Letter == letter;
    }

    private void ScanDriveButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement fe && fe.Tag is char letter)
        {
            if (_pendingBannerDriveLetter == letter)
                UsbBanner.Visibility = Visibility.Collapsed;
            _ = _indexManager.IndexDriveAsync(letter);
        }
    }

    private void EjectDriveButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement fe && fe.Tag is char letter)
            EjectDriveWithFeedback(letter);
    }

    public void EjectDriveWithFeedback(char letter) => _ = EjectDriveWithFeedbackAsync(letter);

    private async Task EjectDriveWithFeedbackAsync(char letter)
    {
        char upper = char.ToUpperInvariant(letter);
        string driveTitle = _indexManager.Drives
            .FirstOrDefault(d => d.Letter == upper)?.DisplayTitle ?? $"{upper}:";

        if (_pendingBannerDriveLetter == upper)
            UsbBanner.Visibility = Visibility.Collapsed;
        if (_driveFilter == upper)
            SetDriveFilter('\0');

        Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
        (bool Success, string Message) res;
        try
        {
            res = await Task.Run(() => _indexManager.EjectRemovableDrive(upper));
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }

        if (res.Success)
        {
            _app.TrayManager?.ShowBriefPushNotification(
                "ניתן להוציא את החומרה בבטחה",
                $"הכונן {driveTitle} נותק בבטחה ומוכן להוצאה מהמחשב.",
                3500);
            return;
        }

        Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
        List<DriveLockProcess> locks;
        try
        {
            locks = await Task.Run(() => DriveLockDetector.FindLockingProcesses(upper));
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }

        if (!IsVisible || WindowState == WindowState.Minimized)
            _app.ShowMainWindow();

        var dlg = new EjectBlockedDialog(
            upper,
            driveTitle,
            res.Message,
            locks,
            _indexManager.IsAdministrator,
            () => _indexManager.EjectRemovableDrive(upper),
            () => ElevateButton_Click(this, new RoutedEventArgs()))
        {
            Owner = this
        };

        if (dlg.ShowDialog() == true && dlg.EjectSucceeded)
        {
            _app.TrayManager?.ShowBriefPushNotification(
                "ניתן להוציא את החומרה בבטחה",
                $"הכונן {driveTitle} נותק בבטחה ומוכן להוצאה מהמחשב.",
                3500);
        }
    }

    private void UsbBannerScan_Click(object sender, RoutedEventArgs e)
    {
        UsbBanner.Visibility = Visibility.Collapsed;
        if (_pendingBannerDriveLetter != '\0')
            _ = _indexManager.IndexDriveAsync(_pendingBannerDriveLetter);
    }

    private void UsbBannerEject_Click(object sender, RoutedEventArgs e)
    {
        UsbBanner.Visibility = Visibility.Collapsed;
        if (_pendingBannerDriveLetter != '\0')
            EjectDriveWithFeedback(_pendingBannerDriveLetter);
    }

    private void UsbBannerDismiss_Click(object sender, RoutedEventArgs e)
    {
        UsbBanner.Visibility = Visibility.Collapsed;
    }

    private void RefreshAllButton_Click(object sender, RoutedEventArgs e)
    {
        InvalidateFilterCache();
        _ = _indexManager.IndexAllFixedDrivesAsync();
    }

    private void RefreshDropdownButton_Click(object sender, RoutedEventArgs e)
    {
        _indexManager.RefreshDrivesList();
        var menu = new System.Windows.Controls.ContextMenu
        {
            FlowDirection = System.Windows.FlowDirection.RightToLeft,
            PlacementTarget = RefreshDropdownButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom
        };

        var allItem = new System.Windows.Controls.MenuItem
        {
            Header = "רענן הכל (כוננים פעילים)",
            FontWeight = FontWeights.SemiBold
        };
        allItem.Click += (_, _) =>
        {
            InvalidateFilterCache();
            _ = _indexManager.IndexAllFixedDrivesAsync();
        };
        menu.Items.Add(allItem);

        if (_indexManager.Drives.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var drv in _indexManager.Drives)
            {
                string kindTag = drv.IsRemovable ? "חיצוני / USB" : "פנימי";
                string statusTag = drv.IsScanning
                    ? "סורק..."
                    : (drv.IsIndexed ? $"{drv.EntryCount:N0} פריטים" : "לא נסרק");
                var item = new System.Windows.Controls.MenuItem
                {
                    Header = $"{drv.DisplayTitle}  •  {kindTag} ({statusTag})"
                };
                char letter = drv.Letter;
                item.Click += (_, _) =>
                {
                    if (_pendingBannerDriveLetter == letter)
                        UsbBanner.Visibility = Visibility.Collapsed;
                    InvalidateFilterCache();
                    _ = _indexManager.IndexDriveAsync(letter);
                };
                menu.Items.Add(item);
            }
        }

        menu.IsOpen = true;
    }

    private void ElevateButton_Click(object sender, RoutedEventArgs e)
    {
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exePath)) return;

        try
        {
            var psi = new ProcessStartInfo(exePath)
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(psi);
            _app.ExitApplication();
        }
        catch
        {
            // User canceled UAC prompt
        }
    }

    private void UpdateThemeButtonUi()
    {
        if (ThemeIconLight is null || ThemeIconDark is null || ThemeIconSystem is null) return;
        ThemeIconLight.Visibility = _settings.Theme == ThemePreference.Light ? Visibility.Visible : Visibility.Collapsed;
        ThemeIconDark.Visibility = _settings.Theme == ThemePreference.Dark ? Visibility.Visible : Visibility.Collapsed;
        ThemeIconSystem.Visibility = _settings.Theme == ThemePreference.System ? Visibility.Visible : Visibility.Collapsed;
        ThemeToggleButton.ToolTip = _settings.Theme switch
        {
            ThemePreference.Light => "ערכת נושא: בהיר • לחץ להחלפה לכהה (Ctrl+T)",
            ThemePreference.Dark => "ערכת נושא: כהה • לחץ להחלפה למצב מערכת (Ctrl+T)",
            _ => "ערכת נושא: לפי המערכת • לחץ להחלפה לבהיר (Ctrl+T)"
        };
    }

    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.Theme = _settings.Theme switch
        {
            ThemePreference.Light => ThemePreference.Dark,
            ThemePreference.Dark => ThemePreference.System,
            _ => ThemePreference.Light
        };
        ThemeManager.Apply(_settings.Theme);
        UpdateThemeButtonUi();
        _settings.Save();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => OpenSettingsDialog();

    public void OpenSettingsDialog()
    {
        var dlg = new SettingsWindow(_settings, _indexManager) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _app.TrayManager?.SetVisible(_settings.ShowTrayIcon);
            UpdateModeBadge();
            UpdateSearchModeUi();

            _suppressInputEvents = true;
            IgnoreHiddenToggle.IsChecked = _settings.IgnoreHiddenItems;
            IgnoreShortcutsToggle.IsChecked = _settings.IgnoreShortcuts;
            _suppressInputEvents = false;

            if (dlg.ThemeChanged)
            {
                ThemeManager.Apply(_settings.Theme);
                UpdateThemeButtonUi();
            }

            if (dlg.HotKeyChanged)
                RegisterConfiguredHotKey();

            InvalidateFilterCache();

            if (dlg.DrivesSelectionChanged)
            {
                foreach (char excl in _settings.ExcludedFixedDrives)
                    _indexManager.ReleaseDriveResources(excl, removeEntries: true);
                _ = _indexManager.IndexAllFixedDrivesAsync();
            }
            else if (dlg.WatchSettingChanged)
            {
                _indexManager.SetWatchersEnabled(_settings.WatchFixedNtfsDrives);
            }

            ScheduleSearch(immediate: true);
        }
    }

    // --- Filter Buttons ---

    private void ClearNameButton_Click(object sender, RoutedEventArgs e)
    {
        NameQueryBox.Clear();
        NameQueryBox.Focus();
    }

    private void ClearPathButton_Click(object sender, RoutedEventArgs e)
    {
        PathQueryBox.Clear();
        PathQueryBox.Focus();
    }

    private void ClearAllButton_Click(object sender, RoutedEventArgs e) => ClearAllFilters();

    private void ClearAllFilters()
    {
        _suppressInputEvents = true;
        NameQueryBox.Clear();
        PathQueryBox.Clear();
        SizeValueBox.Clear();
        ItemTypeCombo.SelectedIndex = 0;
        SizeOpCombo.SelectedIndex = 0;
        CategoryCombo.SelectedIndex = 0;
        SetDriveFilter('\0');
        _suppressInputEvents = false;

        UpdateNameQueryDirection();
        ScheduleSearch(immediate: true);
        NameQueryBox.Focus();
    }

    private void BrowseFolderButton_Click(object sender, RoutedEventArgs e)
    {
        using var fbd = new WinForms.FolderBrowserDialog
        {
            Description = "בחר תיקייה לסינון החיפוש",
            UseDescriptionForTitle = true
        };
        if (Directory.Exists(PathQueryBox.Text.Trim()))
            fbd.SelectedPath = PathQueryBox.Text.Trim();

        if (fbd.ShowDialog() == WinForms.DialogResult.OK)
        {
            PathQueryBox.Text = fbd.SelectedPath;
            ScheduleSearch(immediate: true);
        }
    }

    // --- Sorting ---

    private void GridViewColumnHeader_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is GridViewColumnHeader header && header.Tag is string tagStr)
        {
            if (Enum.TryParse<SortColumn>(tagStr, out var col))
            {
                if (_sortColumn == col)
                {
                    _sortAscending = !_sortAscending;
                }
                else
                {
                    _sortColumn = col;
                    // Size & Date default to largest/newest first on initial click
                    _sortAscending = col is not (SortColumn.Size or SortColumn.DateModified);
                }
                SyncGridSortUi();
                ScheduleSearch(immediate: true, sortOnly: true);
            }
        }
    }

    // --- Results Interaction, Context Menu & Drag/Drop ---

    private FileEntry[] GetSelectedEntries() =>
        ResultsListView.SelectedItems.OfType<FileEntry>().ToArray();

    private ScrollViewer? GetResultsScrollViewer()
    {
        if (_resultsScrollViewer is not null && PresentationSource.FromVisual(_resultsScrollViewer) is not null)
            return _resultsScrollViewer;

        _resultsScrollViewer = FindOuterScrollViewer(ResultsListView);
        return _resultsScrollViewer;
    }

    private static ScrollViewer? FindOuterScrollViewer(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv)
                return sv;

            var nested = FindOuterScrollViewer(child);
            if (nested is not null)
                return nested;
        }
        return null;
    }

    private void ResultsListView_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        ScrollViewer? sv = GetResultsScrollViewer();
        if (sv is null)
            return;

        if (Keyboard.Modifiers == ModifierKeys.Shift && sv.ScrollableWidth > 0)
        {
            double targetX = Math.Clamp(sv.HorizontalOffset - (e.Delta * 0.35), 0, sv.ScrollableWidth);
            sv.ScrollToHorizontalOffset(targetX);
            e.Handled = true;
            return;
        }

        if (sv.ScrollableHeight <= 0)
            return;

        double factor = _settings.ViewMode == ResultsViewMode.Grid ? 0.65 : 0.35;
        double target = Math.Clamp(sv.VerticalOffset - (e.Delta * factor), 0, sv.ScrollableHeight);
        sv.ScrollToVerticalOffset(target);
        e.Handled = true;
    }

    private void ResultsListView_ManipulationBoundaryFeedback(object sender, ManipulationBoundaryFeedbackEventArgs e)
    {
        e.Handled = true;
    }

    private void ResultsListView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep)
        {
            DependencyObject? cur = dep;
            while (cur is not null && cur is not ListViewItem)
            {
                if (cur is GridViewColumnHeader) return;
                cur = VisualTreeHelper.GetParent(cur);
            }
            if (cur is ListViewItem)
                OpenSelectedEntries();
        }
    }

    private void ResultsListView_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            OpenContainingFolder();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            OpenSelectedEntries();
            e.Handled = true;
        }
        else if (e.Key == Key.C && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            CopyFullPaths();
            e.Handled = true;
        }
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
        {
            CopyFilesToClipboard();
            e.Handled = true;
        }
        else if (e.Key == Key.F2)
        {
            RenameSelectedEntry();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            DeleteSelectedEntries(permanent: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            DeleteSelectedEntries(permanent: false);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            ShowProperties();
            e.Handled = true;
        }
    }

    private void ResultsListView_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
        _isDragging = false;
    }

    private void ResultsListView_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _isDragging) return;

        Point current = e.GetPosition(null);
        Vector diff = _dragStartPoint - current;

        if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            var selected = GetSelectedEntries();
            if (selected.Length == 0) return;

            DependencyObject? dep = e.OriginalSource as DependencyObject;
            bool overItem = false;
            while (dep is not null)
            {
                if (dep is ListViewItem) { overItem = true; break; }
                dep = VisualTreeHelper.GetParent(dep);
            }
            if (!overItem) return;

            string[] paths = selected.Select(x => x.FullPath).Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
            if (paths.Length == 0) return;

            _isDragging = true;
            try
            {
                var data = new DataObject(DataFormats.FileDrop, paths);
                DragDrop.DoDragDrop(ResultsListView, data, DragDropEffects.Copy | DragDropEffects.Move);
            }
            catch { }
            finally
            {
                _isDragging = false;
            }
        }
    }

    private void ResultsContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (ResultsListView.SelectedItems.Count == 0)
            ResultsContextMenu.IsOpen = false;
    }

    private void CtxOpen_Click(object sender, RoutedEventArgs e) => OpenSelectedEntries();
    private void CtxOpenFolder_Click(object sender, RoutedEventArgs e) => OpenContainingFolder();
    private void CtxCopyFiles_Click(object sender, RoutedEventArgs e) => CopyFilesToClipboard();
    private void CtxCopyFullPath_Click(object sender, RoutedEventArgs e) => CopyFullPaths();
    private void CtxCopyFileName_Click(object sender, RoutedEventArgs e) => CopyFileNames();
    private void CtxCopyFolderPath_Click(object sender, RoutedEventArgs e) => CopyFolderPaths();
    private void CtxRename_Click(object sender, RoutedEventArgs e) => RenameSelectedEntry();
    private void CtxDelete_Click(object sender, RoutedEventArgs e) => DeleteSelectedEntries(permanent: false);
    private void CtxPermanentDelete_Click(object sender, RoutedEventArgs e) => DeleteSelectedEntries(permanent: true);
    private void CtxProperties_Click(object sender, RoutedEventArgs e) => ShowProperties();

    private void OpenSelectedEntries()
    {
        foreach (FileEntry entry in GetSelectedEntries().Take(5))
        {
            try
            {
                Process.Start(new ProcessStartInfo(entry.FullPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"לא ניתן לפתוח את \"{entry.Name}\":\n{ex.Message}", "שגיאה", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void OpenContainingFolder()
    {
        FileEntry? entry = GetSelectedEntries().FirstOrDefault();
        if (entry is null) return;

        try
        {
            Process.Start("explorer.exe", $"/select,\"{entry.FullPath}\"");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "שגיאה", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CopyFilesToClipboard()
    {
        var paths = GetSelectedEntries().Select(e => e.FullPath).ToArray();
        if (paths.Length == 0) return;

        var col = new StringCollection();
        col.AddRange(paths);
        Clipboard.SetFileDropList(col);
        StatusTextBlock.Text = $"הועתקו {paths.Length} פריטים ללוח";
    }

    private void CopyFullPaths()
    {
        var paths = GetSelectedEntries().Select(e => e.FullPath).ToArray();
        if (paths.Length == 0) return;
        Clipboard.SetText(string.Join(Environment.NewLine, paths));
        StatusTextBlock.Text = "הנתיב המלא הועתק ללוח";
    }

    private void CopyFileNames()
    {
        var names = GetSelectedEntries().Select(e => e.Name).ToArray();
        if (names.Length == 0) return;
        Clipboard.SetText(string.Join(Environment.NewLine, names));
        StatusTextBlock.Text = "שם הקובץ הועתק ללוח";
    }

    private void CopyFolderPaths()
    {
        var dirs = GetSelectedEntries().Select(e => e.DirectoryPath).Distinct().ToArray();
        if (dirs.Length == 0) return;
        Clipboard.SetText(string.Join(Environment.NewLine, dirs));
        StatusTextBlock.Text = "נתיב התיקייה הועתק ללוח";
    }

    private void RenameSelectedEntry()
    {
        FileEntry? entry = GetSelectedEntries().FirstOrDefault();
        if (entry is null) return;

        var dlg = new RenameDialog(entry.Name) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.NewName == entry.Name) return;

        string oldFull = entry.FullPath;
        string newFull = entry.DirectoryPath.EndsWith('\\')
            ? string.Concat(entry.DirectoryPath, dlg.NewName)
            : string.Concat(entry.DirectoryPath, "\\", dlg.NewName);

        try
        {
            if (entry.IsDirectory)
                Directory.Move(oldFull, newFull);
            else
                File.Move(oldFull, newFull);

            entry.Name = dlg.NewName;
            InvalidateFilterCache();
            ScheduleSearch(immediate: true);
            StatusTextBlock.Text = $"השם שונה ל־{dlg.NewName}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"שינוי השם נכשל:\n{ex.Message}", "שגיאה", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void DeleteSelectedEntries(bool permanent)
    {
        var selected = GetSelectedEntries();
        if (selected.Length == 0) return;

        string title = permanent ? "מחיקה לצמיתות" : "מחיקה לסל המיחזור";
        string prompt = permanent
            ? (selected.Length == 1
                ? $"האם למחוק לצמיתות את \"{selected[0].Name}\"?\nפעולה זו אינה ניתנת לביטול והקובץ לא יישלח לסל המיחזור."
                : $"האם למחוק לצמיתות {selected.Length} פריטים נבחרים?\nפעולה זו אינה ניתנת לביטול.")
            : (selected.Length == 1
                ? $"האם להעביר את \"{selected[0].Name}\" לסל המיחזור?"
                : $"האם להעביר {selected.Length} פריטים נבחרים לסל המיחזור?");

        MessageBoxImage icon = permanent ? MessageBoxImage.Warning : MessageBoxImage.Question;
        if (MessageBox.Show(this, prompt, title, MessageBoxButton.YesNo, icon) != MessageBoxResult.Yes)
            return;

        int deleted = 0;
        foreach (FileEntry entry in selected)
        {
            try
            {
                if (permanent)
                {
                    if (entry.IsDirectory && Directory.Exists(entry.FullPath))
                    {
                        Directory.Delete(entry.FullPath, recursive: true);
                        entry.IsRemoved = true;
                        deleted++;
                    }
                    else if (!entry.IsDirectory && File.Exists(entry.FullPath))
                    {
                        File.Delete(entry.FullPath);
                        entry.IsRemoved = true;
                        deleted++;
                    }
                }
                else
                {
                    if (entry.IsDirectory && Directory.Exists(entry.FullPath))
                    {
                        FileSystem.DeleteDirectory(entry.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                        entry.IsRemoved = true;
                        deleted++;
                    }
                    else if (!entry.IsDirectory && File.Exists(entry.FullPath))
                    {
                        FileSystem.DeleteFile(entry.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                        entry.IsRemoved = true;
                        deleted++;
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"שגיאה במחיקת \"{entry.Name}\":\n{ex.Message}", "שגיאה", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        if (deleted > 0)
        {
            InvalidateFilterCache();
            ScheduleSearch(immediate: true);

            foreach (char ltr in selected.Select(s => s.DriveLetter).Distinct())
            {
                var drv = _indexManager.Drives.FirstOrDefault(d => d.Letter == ltr);
                if (drv is not null && !drv.IsWatching)
                    _ = _indexManager.IndexDriveAsync(ltr);
            }
            StatusTextBlock.Text = permanent
                ? $"נמחקו לצמיתות {deleted} פריטים"
                : $"הועברו {deleted} פריטים לסל המיחזור";
        }
    }

    private void ShowProperties()
    {
        FileEntry? entry = GetSelectedEntries().FirstOrDefault();
        if (entry is null) return;

        var sei = new Win32Native.SHELLEXECUTEINFOW
        {
            cbSize = Marshal.SizeOf<Win32Native.SHELLEXECUTEINFOW>(),
            fMask = Win32Native.SEE_MASK_INVOKEIDLIST,
            hwnd = new WindowInteropHelper(this).Handle,
            lpVerb = "properties",
            lpFile = entry.FullPath,
            nShow = 1
        };
        Win32Native.ShellExecuteExW(ref sei);
    }
}
