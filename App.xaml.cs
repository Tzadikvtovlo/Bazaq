using System;
using System.Linq;
using System.Threading;
using System.Windows;
using Bazaq.Helpers;
using Bazaq.Indexing;
using Bazaq.Models;
using Bazaq.UI;

namespace Bazaq;

public partial class App : System.Windows.Application
{
    private const string MutexName = @"Local\Bazaq_SingleInstance_Mutex";
    private const string ShowEventName = @"Local\Bazaq_ShowWindow_Event";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showEvent;
    private Thread? _showListenerThread;
    private volatile bool _isExiting;

    public AppSettings Settings { get; private set; } = null!;
    public DriveIndexManager IndexManager { get; private set; } = null!;
    public TrayIconManager? TrayManager { get; private set; }
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            try
            {
                using var ev = EventWaitHandle.OpenExisting(ShowEventName);
                ev.Set();
            }
            catch { }
            Shutdown();
            return;
        }

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);

        Settings = AppSettings.Load();
        ThemeManager.Apply(Settings.Theme);

        IndexManager = new DriveIndexManager(Settings);
        StartupTaskHelper.SyncStartupPathSilently(
            Settings.StartWithWindows,
            Settings.StartMinimizedOnStartup,
            Settings.StartAsAdministratorOnStartup,
            IndexManager.IsAdministrator);
        _mainWindow = new MainWindow(this, Settings, IndexManager);

        TrayManager = new TrayIconManager(
            IndexManager,
            showWindowAction: () => Dispatcher.Invoke(ShowMainWindow),
            refreshAction: () => _ = IndexManager.IndexAllFixedDrivesAsync(),
            openSettingsAction: () => Dispatcher.Invoke(() =>
            {
                ShowMainWindow();
                _mainWindow.OpenSettingsDialog();
            }),
            checkUpdatesAction: () => Dispatcher.Invoke(() =>
            {
                ShowMainWindow();
                _ = UpdateChecker.CheckForUpdatesInteractiveAsync(_mainWindow);
            }),
            ejectDriveAction: ltr => Dispatcher.Invoke(() => _mainWindow.EjectDriveWithFeedback(ltr)),
            exitAction: () => Dispatcher.Invoke(ExitApplication));

        TrayManager.SetVisible(Settings.ShowTrayIcon);

        StartShowSignalListener();

        bool startMinimized = e.Args.Any(a =>
            a.Equals("--minimized", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("-m", StringComparison.OrdinalIgnoreCase));

        if (startMinimized && Settings.ShowTrayIcon)
        {
            _mainWindow.Show();
            _mainWindow.Hide();
        }
        else
        {
            _mainWindow.Show();
        }

        _ = IndexManager.StartupIndexAsync();
    }

    private void StartShowSignalListener()
    {
        _showListenerThread = new Thread(() =>
        {
            while (!_isExiting && _showEvent is not null)
            {
                try
                {
                    if (_showEvent.WaitOne(1000))
                    {
                        if (_isExiting) break;
                        Dispatcher.BeginInvoke(ShowMainWindow);
                    }
                }
                catch
                {
                    break;
                }
            }
        })
        {
            IsBackground = true,
            Name = "BazaqShowSignalListener"
        };
        _showListenerThread.Start();
    }

    public void ShowMainWindow()
    {
        if (_mainWindow is null) return;
        if (!_mainWindow.IsVisible)
            _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
        _mainWindow.FocusSearchBox();
    }

    public void ExitApplication()
    {
        if (_isExiting) return;
        _isExiting = true;

        // Hide UI & remove tray icon immediately so shutdown feels instant
        try { _mainWindow?.Hide(); } catch { }
        try { TrayManager?.Dispose(); } catch { }
        try { Settings.Save(); } catch { }

        // Stop watchers/scans in parallel first; only re-compress caches if changes occurred
        IndexManager.Dispose();
        if (IndexManager.HasDirtyCaches)
            IndexManager.SaveAllCaches(onlyDirty: true);

        try { _mainWindow?.ForceClose(); } catch { }
        try { _showEvent?.Set(); } catch { }
        _showEvent?.Dispose();
        try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }
}
