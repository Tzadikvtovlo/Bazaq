using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using Bazaq.Helpers;
using Bazaq.Indexing;

namespace Bazaq.UI;

public partial class EjectBlockedDialog : Window
{
    private readonly char _driveLetter;
    private readonly string _driveTitle;
    private readonly bool _isAdmin;
    private readonly Func<(bool Success, string Message)> _retryEjectFunc;
    private readonly Action _elevateAction;

    public bool EjectSucceeded { get; private set; }

    public EjectBlockedDialog(
        char driveLetter,
        string driveTitle,
        string ejectErrorMessage,
        List<DriveLockProcess> initialLocks,
        bool isAdmin,
        Func<(bool Success, string Message)> retryEjectFunc,
        Action elevateAction)
    {
        InitializeComponent();
        _driveLetter = char.ToUpperInvariant(driveLetter);
        _driveTitle = driveTitle;
        _isAdmin = isAdmin;
        _retryEjectFunc = retryEjectFunc;
        _elevateAction = elevateAction;

        HeaderText.Text = $"לא ניתן לנתק כעת את הכונן {_driveTitle}";
        SubHeaderText.Text = initialLocks.Count > 0
            ? "התוכנות הבאות מחזיקות קבצים או תיקיות פתוחות בכונן. סגור אותן ולחץ על \"נסה לנתק שוב\":"
            : ejectErrorMessage;

        SourceInitialized += (_, _) => ThemeManager.ApplyWindowChrome(this);
        BindLocks(initialLocks, ejectErrorMessage);
    }

    private void BindLocks(List<DriveLockProcess> locks, string fallbackMsg)
    {
        if (locks.Count > 0)
        {
            LocksItemsControl.ItemsSource = locks;
            LocksScroll.Visibility = Visibility.Visible;
            NoLocksPanel.Visibility = Visibility.Collapsed;
            ElevateButton.Visibility = Visibility.Collapsed;
            SubHeaderText.Text = "התוכנות הבאות מחזיקות קבצים או תיקיות פתוחות בכונן. סגור אותן ולחץ על \"נסה לנתק שוב\":";
        }
        else
        {
            LocksItemsControl.ItemsSource = null;
            LocksScroll.Visibility = Visibility.Collapsed;
            NoLocksPanel.Visibility = Visibility.Visible;
            SubHeaderText.Text = fallbackMsg;

            if (_isAdmin)
            {
                NoLocksText.Text = "לא זוהו תוכנות עם קובץ פתוח. ייתכן שחלון סייר הקבצים פתוח על הכונן או שמנהל ההתקן ממתין לסיום כתיבה (Cache).";
                ElevateButton.Visibility = Visibility.Collapsed;
            }
            else
            {
                NoLocksText.Text = "לא זוהו תוכנות משתמש שנועלות את הכונן. ייתכן שתהליך מערכת או תוכנה בהרשאות מנהל (כמו אנטיוירוס או סייר פתוח) תופסים אותו.";
                ElevateButton.Visibility = Visibility.Visible;
            }
        }
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        SetBusy(true);
        try
        {
            var locks = await Task.Run(() => DriveLockDetector.FindLockingProcesses(_driveLetter));
            BindLocks(locks, SubHeaderText.Text);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void RetryEjectButton_Click(object sender, RoutedEventArgs e)
    {
        SetBusy(true);
        try
        {
            var res = await Task.Run(_retryEjectFunc);
            if (res.Success)
            {
                EjectSucceeded = true;
                DialogResult = true;
                return;
            }

            var locks = await Task.Run(() => DriveLockDetector.FindLockingProcesses(_driveLetter));
            BindLocks(locks, res.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ElevateButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
        _elevateAction();
    }

    private void SetBusy(bool busy)
    {
        RefreshButton.IsEnabled = !busy;
        RetryEjectButton.IsEnabled = !busy;
        ElevateButton.IsEnabled = !busy;
        Cursor = busy ? System.Windows.Input.Cursors.Wait : null;
    }
}

