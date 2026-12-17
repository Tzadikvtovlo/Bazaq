using System;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using Bazaq.Indexing;
using Bazaq.Native;
using WinForms = System.Windows.Forms;

namespace Bazaq.Helpers;

public sealed class TrayIconManager : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly Icon? _balloonIcon;
    private readonly DriveIndexManager _indexManager;
    private readonly Action _showWindowAction;
    private readonly Action _refreshAction;
    private readonly Action _openSettingsAction;
    private readonly Action _checkUpdatesAction;
    private readonly Action<char> _ejectDriveAction;
    private readonly Action _exitAction;
    private bool _desiredVisible;

    public TrayIconManager(
        DriveIndexManager indexManager,
        Action showWindowAction,
        Action refreshAction,
        Action openSettingsAction,
        Action checkUpdatesAction,
        Action<char> ejectDriveAction,
        Action exitAction)
    {
        _indexManager = indexManager;
        _showWindowAction = showWindowAction;
        _refreshAction = refreshAction;
        _openSettingsAction = openSettingsAction;
        _checkUpdatesAction = checkUpdatesAction;
        _ejectDriveAction = ejectDriveAction;
        _exitAction = exitAction;

        Icon? appIcon = LoadAppIcon();
        _balloonIcon = LoadBalloonIcon();
        _notifyIcon = new WinForms.NotifyIcon
        {
            Text = "בזק — חיפוש קבצים מהיר",
            Icon = appIcon ?? SystemIcons.Application,
            Visible = false
        };

        _notifyIcon.DoubleClick += (_, _) => _showWindowAction();
        _notifyIcon.BalloonTipClicked += (_, _) => _showWindowAction();
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
                _showWindowAction();
        };

        BuildContextMenu();
    }

    private static Icon? LoadAppIcon()
    {
        try
        {
            var streamInfo = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Bazaq.ico"));
            if (streamInfo is not null)
                return new Icon(streamInfo.Stream);
        }
        catch { }

        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
                return Icon.ExtractAssociatedIcon(exe);
        }
        catch { }

        return null;
    }

    private static Icon? LoadBalloonIcon()
    {
        try
        {
            var streamInfo = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Bazaq.ico"));
            if (streamInfo is not null)
            {
                using var s = streamInfo.Stream;
                return new Icon(s, new System.Drawing.Size(256, 256));
            }
        }
        catch { }

        return LoadAppIcon();
    }

    private void BuildContextMenu()
    {
        var menu = new WinForms.ContextMenuStrip
        {
            RightToLeft = WinForms.RightToLeft.Yes
        };

        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();

            var openItem = new WinForms.ToolStripMenuItem("פתח את בזק")
            {
                Font = new Font(menu.Font, System.Drawing.FontStyle.Bold)
            };
            openItem.Click += (_, _) => _showWindowAction();
            menu.Items.Add(openItem);

            var refreshItem = new WinForms.ToolStripMenuItem("רענן אינדקס כוננים");
            refreshItem.Click += (_, _) => _refreshAction();
            menu.Items.Add(refreshItem);

            var removables = _indexManager.Drives.Where(d => d.IsRemovable).ToList();
            if (removables.Count > 0)
            {
                var ejectMenu = new WinForms.ToolStripMenuItem("הוצא כונן נשלף בבטחה");
                foreach (var drv in removables)
                {
                    char letter = drv.Letter;
                    var sub = new WinForms.ToolStripMenuItem(drv.DisplayTitle);
                    sub.Click += (_, _) => _ejectDriveAction(letter);
                    ejectMenu.DropDownItems.Add(sub);
                }
                menu.Items.Add(ejectMenu);
            }

            menu.Items.Add(new WinForms.ToolStripSeparator());

            var settingsItem = new WinForms.ToolStripMenuItem("הגדרות");
            settingsItem.Click += (_, _) => _openSettingsAction();
            menu.Items.Add(settingsItem);

            var updatesItem = new WinForms.ToolStripMenuItem("בדוק עדכונים (GitHub)");
            updatesItem.Click += (_, _) => _checkUpdatesAction();
            menu.Items.Add(updatesItem);

            var exitItem = new WinForms.ToolStripMenuItem("יציאה");
            exitItem.Click += (_, _) => _exitAction();
            menu.Items.Add(exitItem);
        };

        _notifyIcon.ContextMenuStrip = menu;
    }

    public void SetVisible(bool visible)
    {
        _desiredVisible = visible;
        _notifyIcon.Visible = visible;
    }

    public void ShowBriefPushNotification(string title, string message, int durationMs = 3500)
    {
        var app = System.Windows.Application.Current;
        if (app is not null)
        {
            app.Dispatcher.BeginInvoke(() =>
                Bazaq.UI.PushToastWindow.ShowToast(title, message, durationMs, _showWindowAction));
            return;
        }

        try
        {
            bool temporarilyShown = false;
            if (!_notifyIcon.Visible)
            {
                _notifyIcon.Visible = true;
                temporarilyShown = true;
            }

            if (!TryShowCustomIconBalloon(title, message, durationMs))
            {
                _notifyIcon.ShowBalloonTip(durationMs, title, message, WinForms.ToolTipIcon.None);
            }

            if (temporarilyShown)
            {
                var hideTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(Math.Max(durationMs, 5500))
                };
                hideTimer.Tick += (_, _) =>
                {
                    hideTimer.Stop();
                    if (!_desiredVisible)
                        _notifyIcon.Visible = false;
                };
                hideTimer.Start();
            }
        }
        catch { }
    }

    private bool TryShowCustomIconBalloon(string title, string message, int durationMs)
    {
        try
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            object? idObj = typeof(WinForms.NotifyIcon).GetField("id", flags)?.GetValue(_notifyIcon);
            object? winObj = typeof(WinForms.NotifyIcon).GetField("window", flags)?.GetValue(_notifyIcon);
            if (idObj is not int uid || winObj is not WinForms.NativeWindow nw || nw.Handle == IntPtr.Zero)
                return false;

            IntPtr hBalloon = (_balloonIcon ?? _notifyIcon.Icon)?.Handle ?? IntPtr.Zero;
            var nid = new Win32Native.NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<Win32Native.NOTIFYICONDATAW>(),
                hWnd = nw.Handle,
                uID = (uint)uid,
                uFlags = Win32Native.NIF_INFO,
                szInfoTitle = title.Length > 63 ? title[..63] : title,
                szInfo = message.Length > 255 ? message[..255] : message,
                uTimeoutOrVersion = (uint)durationMs,
                dwInfoFlags = Win32Native.NIIF_USER | Win32Native.NIIF_LARGE_ICON,
                hBalloonIcon = hBalloon
            };

            return Win32Native.Shell_NotifyIconW(Win32Native.NIM_MODIFY, ref nid);
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _balloonIcon?.Dispose();
    }
}

