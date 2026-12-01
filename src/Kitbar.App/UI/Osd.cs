// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Kitbar.App.Interop;

namespace Kitbar.App.UI;

/// <summary>A small click-through message near the bottom of the screen ("Microphone muted").</summary>
public static class Osd
{
    private static Window? _window;
    private static TextBlock? _text;
    private static DispatcherTimer? _timer;

    public static void Show(string message, double seconds = 1.4)
    {
        var app = Application.Current;
        if (app is null) return;
        if (!app.Dispatcher.CheckAccess()) { app.Dispatcher.BeginInvoke(() => Show(message, seconds)); return; }

        if (_window is null) Create();
        _text!.Text = message;
        _window!.Opacity = 1;
        _window.Show();
        _window.UpdateLayout();
        var wa = SystemParameters.WorkArea;
        _window.Left = wa.Left + (wa.Width - _window.ActualWidth) / 2;
        _window.Top = wa.Bottom - _window.ActualHeight - 80;
        _timer!.Interval = TimeSpan.FromSeconds(seconds);
        _timer.Stop();
        _timer.Start();
    }

    private static void Create()
    {
        _text = new TextBlock { Foreground = Brushes.White, FontSize = 15, FontWeight = FontWeights.SemiBold };
        _window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            Topmost = true, ShowInTaskbar = false, ShowActivated = false, SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize, Focusable = false,
            Content = new Border
            {
                CornerRadius = new CornerRadius(12), Padding = new Thickness(20, 12, 20, 12),
                Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x1F, 0x1F, 0x24)), Child = _text,
            },
        };
        _window.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(_window).Handle;
            var ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE,
                new IntPtr(ex | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
        };
        _timer = new DispatcherTimer();
        _timer.Tick += (_, _) => { _timer.Stop(); _window.Hide(); };
    }
}
