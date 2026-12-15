using System;
using System.Drawing;
using System.Linq;
using System.Windows;
using Bazaq.Indexing;
using WinForms = System.Windows.Forms;

namespace Bazaq.Helpers;

public sealed class TrayIconManager : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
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
        _notifyIcon = new WinForms.NotifyIcon
        {
            Text = "בזק — חיפוש קבצים מהיר",
            Icon = appIcon ?? SystemIcons.Application,
            Visible = false
        };

        _notifyIcon.DoubleClick += (_, _) => _showWindowAction();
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
        try
        {
            bool temporarilyShown = false;
            if (!_notifyIcon.Visible)
            {
                _notifyIcon.Visible = true;
                temporarilyShown = true;
            }

            _notifyIcon.ShowBalloonTip(durationMs, title, message, WinForms.ToolTipIcon.Info);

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

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
    }
}
