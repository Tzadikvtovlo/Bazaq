using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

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
            UpdateLayout();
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
        Rect wa = SystemParameters.WorkArea;
        try
        {
            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget is not null)
            {
                var screen = WinForms.Screen.PrimaryScreen;
                if (screen is not null)
                {
                    var px = screen.WorkingArea;
                    var tl = source.CompositionTarget.TransformFromDevice.Transform(new System.Windows.Point(px.Left, px.Top));
                    var br = source.CompositionTarget.TransformFromDevice.Transform(new System.Windows.Point(px.Right, px.Bottom));
                    wa = new Rect(tl, br);
                }
            }
        }
        catch { }

        if (wa.Width <= 0 || wa.Height <= 0) return;
        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : 112;

        double targetLeft = wa.Left + 10;
        if (targetLeft + w > wa.Right - 10)
            targetLeft = Math.Max(wa.Left + 8, wa.Right - w - 10);

        Left = targetLeft;
        Top = Math.Max(wa.Top + 10, wa.Bottom - h - 10);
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
