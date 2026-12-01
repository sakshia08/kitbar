// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Kitbar.App.Interop;
using Kitbar.App.UI;
using static Kitbar.App.Features.Recorder.RecorderNative;

namespace Kitbar.App.Features.Recorder;

internal static class OverlayWindows
{
    public static Window Bare(UIElement content, bool clickThrough)
    {
        var w = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            Topmost = true, ShowInTaskbar = false, ShowActivated = false, ResizeMode = ResizeMode.NoResize,
            Content = content, Left = -32000, Top = -32000,
        };
        AddExStyle(w, WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | (clickThrough ? WS_EX_TRANSPARENT : 0));
        ExcludeFromCapture(w);
        return w;
    }

    /// <summary>Whether a physical point lies on any display.</summary>
    public static bool OnScreen(int x, int y) => Native.MonitorFromPoint(new Native.POINT { X = x, Y = y }, 0) != IntPtr.Zero;
}

/// <summary>Thin red frame around the recorded area. Click-through and hidden from capture.</summary>
internal sealed class RecordingBorder
{
    private const int Px = 3;
    private readonly Window _window;
    private readonly Border _frame;

    public RecordingBorder(int x, int y, int w, int h)
    {
        _frame = new Border { BorderBrush = new SolidColorBrush(Color.FromArgb(0xE6, 0xE8, 0x11, 0x23)), BorderThickness = new Thickness(2) };
        _window = OverlayWindows.Bare(_frame, clickThrough: true);
        // Just outside the area where possible; clamped to the desktop (it's excluded from capture either way).
        var vs = VirtualScreen();
        int l = Math.Max(vs.X, x - Px), t = Math.Max(vs.Y, y - Px);
        int r = Math.Min(vs.X + vs.W, x + w + Px), b = Math.Min(vs.Y + vs.H, y + h + Px);
        _window.Show();
        Place(_window, l, t, r - l, b - t);
        var dpi = VisualTreeHelper.GetDpi(_window);
        _frame.BorderThickness = new Thickness(Px / dpi.DpiScaleX);
    }

    public void Close() => _window.Close();
}

/// <summary>Small always-on-top bar with elapsed time, Pause/Resume and Stop. Hidden from capture.</summary>
internal sealed class RecordingControlBar
{
    private readonly Window _window;
    private readonly TextBlock _time;
    private readonly Button _pause;
    private readonly Ellipse _dot;

    public event Action? PauseClicked;
    public event Action? StopClicked;

    public RecordingControlBar(int x, int y, int w, int h)
    {
        _dot = new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(Color.FromRgb(0xE8, 0x11, 0x23)), Margin = new Thickness(2, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        _time = new TextBlock
        {
            Text = "0:00", Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeights.SemiBold, MinWidth = 52,
            FontFamily = new FontFamily("Segoe UI Variable, Segoe UI"), VerticalAlignment = VerticalAlignment.Center,
        };
        System.Windows.Documents.Typography.SetNumeralAlignment(_time, FontNumeralAlignment.Tabular);
        _pause = Ui.Button("Pause", () => PauseClicked?.Invoke());
        var stop = Ui.Button("Stop", () => StopClicked?.Invoke(), accent: true);
        _pause.Margin = new Thickness(4, 0, 4, 0);
        stop.Margin = new Thickness(0);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { _dot, _time, _pause, stop } };
        var chrome = new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 6, 6, 6), Child = row,
            Background = new SolidColorBrush(Color.FromArgb(0xEE, 0x1F, 0x1F, 0x24)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
            ToolTip = "Drag to move",
        };
        _window = OverlayWindows.Bare(chrome, clickThrough: false);
        _window.SizeToContent = SizeToContent.WidthAndHeight;
        chrome.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is not (Border or TextBlock or Ellipse or StackPanel)) return;
            try { _window.DragMove(); } catch (InvalidOperationException) { }
        };
        _window.Show();

        // Centered above the area, or just inside its top edge when there's no room above.
        for (int pass = 0; pass < 2; pass++)
        {
            var (bw, bh) = PhysicalSize(_window);
            int bx = x + (w - bw) / 2;
            int by = y - bh - 10;
            if (!OverlayWindows.OnScreen(bx + bw / 2, by)) by = y + 10;
            Place(_window, bx, by);
        }
    }

    public void Update(TimeSpan elapsed, bool paused)
    {
        _time.Text = elapsed.TotalHours >= 1 ? elapsed.ToString(@"h\:mm\:ss") : elapsed.ToString(@"m\:ss");
        _pause.Content = paused ? "Resume" : "Pause";
        _dot.Opacity = paused ? 0.35 : (DateTime.Now.Millisecond < 500 ? 1 : 0.55);
    }

    public void Close() => _window.Close();
}

/// <summary>3-2-1 shown in the middle of the area before recording starts.</summary>
internal static class RecordingCountdown
{
    /// <returns>False when cancelled.</returns>
    public static async Task<bool> RunAsync(int x, int y, int w, int h, CancellationToken ct)
    {
        var number = new TextBlock { Foreground = Brushes.White, FontSize = 64, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var hint = new TextBlock { Text = "Esc or the shortcut cancels", Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
        var box = new Border
        {
            Width = 150, Height = 150, CornerRadius = new CornerRadius(24),
            Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x1F, 0x1F, 0x24)),
            Child = new Grid { Children = { number, new Border { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 12), Child = hint } } },
        };
        var win = OverlayWindows.Bare(box, clickThrough: true);
        win.SizeToContent = SizeToContent.WidthAndHeight;
        using var escape = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // The overlay never takes focus, so watch Esc globally while it's up.
        var poll = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        poll.Tick += (_, _) => { if ((Native.GetAsyncKeyState(0x1B) & 0x8000) != 0) escape.Cancel(); };
        try
        {
            number.Text = "3";
            win.Show();
            for (int pass = 0; pass < 2; pass++)
            {
                var (bw, bh) = PhysicalSize(win);
                Place(win, x + (w - bw) / 2, y + (h - bh) / 2);
            }
            poll.Start();
            for (int i = 3; i >= 1; i--)
            {
                number.Text = i.ToString();
                await Task.Delay(1000, escape.Token);
            }
            return true;
        }
        catch (OperationCanceledException) { return false; }
        finally
        {
            poll.Stop();
            win.Close();
            // Give DWM a moment to remove the overlay before the first frame.
            await Task.Delay(60, CancellationToken.None);
        }
    }
}
