using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Bazaq.UI;

public partial class PushToastWindow : Window
{
    private static PushToastWindow? _activeToast;
    private readonly DispatcherTimer _closeTimer;
    private readonly Action? _onClick;
    private bool _isClosing;

    private PushToastWindow(string title, string message, int durationMs, Action? onClick)
    {
        InitializeComponent();
        _onClick = onClick;
        TitleText.Text = title;
        MessageText.Text = message;

        Opacity = 0;
        _closeTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(Math.Max(durationMs, 4200))
        };
        _closeTimer.Tick += (_, _) =>
        {
            _closeTimer.Stop();
            CloseWithFade();
        };

        Loaded += (_, _) =>
        {
            PositionBottomCorner();
            BeginFade(0, 1, 180);
            _closeTimer.Start();
        };
        SizeChanged += (_, _) => PositionBottomCorner();
    }

    public static void ShowToast(string title, string message, int durationMs, Action? onClick)
    {
        try
        {
            if (_activeToast is not null)
            {
                try { _activeToast.CloseImmediate(); } catch { }
                _activeToast = null;
            }

            var toast = new PushToastWindow(title, message, durationMs, onClick);
            _activeToast = toast;
            toast.Show();
        }
        catch { }
    }

    private void PositionBottomCorner()
    {
        var wa = SystemParameters.WorkArea;
        if (wa.Width <= 0 || wa.Height <= 0) return;
        double h = ActualHeight > 0 ? ActualHeight : 104;
        Left = wa.Left + 8;
        Top = Math.Max(wa.Top + 8, wa.Bottom - h - 8);
    }

    private void BeginFade(double from, double to, int ms, Action? completed = null)
    {
        var anim = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        if (completed is not null)
            anim.Completed += (_, _) => completed();
        BeginAnimation(OpacityProperty, anim);
    }

    private void CloseWithFade()
    {
        if (_isClosing) return;
        _isClosing = true;
        _closeTimer.Stop();
        BeginFade(Opacity, 0, 180, CloseImmediate);
    }

    private void CloseImmediate()
    {
        _isClosing = true;
        _closeTimer.Stop();
        if (ReferenceEquals(_activeToast, this))
            _activeToast = null;
        Close();
    }

    private void Window_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _closeTimer.Stop();
    }

    private void Window_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isClosing)
            _closeTimer.Start();
    }

    private void CardBorder_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        CloseImmediate();
        _onClick?.Invoke();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        CloseImmediate();
    }
}

