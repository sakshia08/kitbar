// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Path = System.Windows.Shapes.Path;
using Rectangle = System.Windows.Shapes.Rectangle;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Kitbar.Core.Color;

namespace Kitbar.App.Features.Capture;

public static partial class RegionSelector
{
    private static Session? _active;

    private static Task<ScreenSelection?> SelectCoreAsync(SelectMode mode, string hint)
    {
        if (_active is not null) return Task.FromResult<ScreenSelection?>(null);
        var vs = ScreenCapture.VirtualScreen();
        var frozen = ScreenCapture.Capture(vs.X, vs.Y, vs.Width, vs.Height);
        var windows = mode == SelectMode.Area ? ScreenCapture.WindowsFrontToBack() : [];
        var session = new Session(mode, hint, frozen, vs, windows);
        _active = session;
        try
        {
            var task = session.Start();
            task.ContinueWith(_ => _active = null, TaskScheduler.FromCurrentSynchronizationContext());
            return task;
        }
        catch (Exception ex)
        {
            Log.Error("Opening the screen selector failed", ex);
            session.Cancel();
            _active = null;
            return Task.FromResult<ScreenSelection?>(null);
        }
    }

    /// <summary>One selection: an overlay per display showing the frozen screen.</summary>
    internal sealed class Session(SelectMode mode, string hint, BitmapSource frozen, Int32Rect virtualScreen, List<(IntPtr Handle, Native.RECT Bounds)> windows)
    {
        private readonly TaskCompletionSource<ScreenSelection?> _done = new();
        private readonly List<Overlay> _overlays = new();

        public SelectMode Mode => mode;
        public string Hint => hint;
        public BitmapSource Frozen => frozen;
        public Int32Rect Virtual => virtualScreen;

        public Task<ScreenSelection?> Start()
        {
            Native.GetCursorPos(out var cursor);
            foreach (var monitor in WindowInfo.Monitors())
            {
                var info = WindowInfo.Info(monitor);
                var r = info.rcMonitor;
                bool underCursor = cursor.X >= r.Left && cursor.X < r.Right && cursor.Y >= r.Top && cursor.Y < r.Bottom;
                var overlay = new Overlay(this, r, info.szDevice);
                _overlays.Add(overlay);
                overlay.Show();
                if (underCursor) { overlay.Activate(); overlay.Focus(); }
            }
            return _done.Task;
        }

        /// <summary>The front-most window under a physical point.</summary>
        public Native.RECT? WindowAt(int x, int y)
        {
            foreach (var (_, b) in windows)
                if (x >= b.Left && x < b.Right && y >= b.Top && y < b.Bottom) return b;
            return null;
        }

        public void Finish(int x, int y, int w, int h, string monitor)
        {
            // Clip to the virtual screen and crop from the frozen image.
            int left = Math.Max(x, virtualScreen.X), top = Math.Max(y, virtualScreen.Y);
            int right = Math.Min(x + w, virtualScreen.X + virtualScreen.Width), bottom = Math.Min(y + h, virtualScreen.Y + virtualScreen.Height);
            if (right - left < 1 || bottom - top < 1) { Cancel(); return; }
            var image = ScreenCapture.Crop(frozen, left - virtualScreen.X, top - virtualScreen.Y, right - left, bottom - top);
            Close();
            _done.TrySetResult(new ScreenSelection(left, top, right - left, bottom - top, image, monitor));
        }

        public void Cancel()
        {
            Close();
            _done.TrySetResult(null);
        }

        private void Close()
        {
            foreach (var o in _overlays) o.CloseQuietly();
            _overlays.Clear();
        }
    }

    internal sealed class Overlay : Window
    {
        private const double MagnifierSize = 132;
        private const int MagnifierPixels = 15;

        private readonly Session _session;
        private readonly Native.RECT _monitor;
        private readonly string _device;
        private readonly Path _dim = new() { Fill = new SolidColorBrush(Color.FromArgb(0x78, 0, 0, 0)), IsHitTestVisible = false };
        private readonly Rectangle _frame = new() { Stroke = Brushes.White, StrokeThickness = 1.5, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        private readonly Border _sizeLabel = Pill();
        private readonly Border _hint = Pill();
        private readonly Canvas _canvas = new() { IsHitTestVisible = false };
        private readonly Image _zoom = new() { Width = MagnifierSize, Height = MagnifierSize, Stretch = Stretch.Fill };
        private readonly Border _magnifier;
        private readonly TextBlock _magnifierText = new() { Foreground = Brushes.White, FontSize = 11, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
        private Native.POINT? _dragStart;
        private bool _closing;

        public Overlay(Session session, Native.RECT monitor, string device)
        {
            _session = session;
            _monitor = monitor;
            _device = device;
            Title = "Kitbar selector";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Left = monitor.Left;
            Top = monitor.Top;
            Width = 100;
            Height = 100;
            Cursor = Cursors.Cross;
            Background = Brushes.Black;

            var image = new Image
            {
                Source = new CroppedBitmap(session.Frozen, new Int32Rect(monitor.Left - session.Virtual.X, monitor.Top - session.Virtual.Y, monitor.Width, monitor.Height)),
                Stretch = Stretch.Fill,
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            RenderOptions.SetBitmapScalingMode(_zoom, BitmapScalingMode.NearestNeighbor);

            var cross = new Rectangle
            {
                Width = MagnifierSize / MagnifierPixels, Height = MagnifierSize / MagnifierPixels, Stroke = Brushes.White, StrokeThickness = 1,
            };
            Canvas.SetLeft(cross, MagnifierSize / 2 - cross.Width / 2);
            Canvas.SetTop(cross, MagnifierSize / 2 - cross.Height / 2);
            var zoomArea = new Canvas { Width = MagnifierSize, Height = MagnifierSize, ClipToBounds = true };
            zoomArea.Children.Add(_zoom);
            zoomArea.Children.Add(cross);
            _magnifier = new Border
            {
                BorderBrush = Brushes.White, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x20, 0x20, 0x24)),
                Child = new StackPanel { Children = { zoomArea, new Border { Padding = new Thickness(6, 3, 6, 4), Child = _magnifierText } } },
            };
            _hint.Child = new TextBlock { Text = session.Hint, Foreground = Brushes.White, FontSize = 13 };
            _canvas.Children.Add(_frame);
            _canvas.Children.Add(_sizeLabel);
            _canvas.Children.Add(_hint);
            _canvas.Children.Add(_magnifier);
            Content = new Grid { Children = { image, _dim, _canvas } };

            SourceInitialized += (_, _) => Place();
            Loaded += (_, _) => { Place(); Refresh(); };
            DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place);
            MouseMove += (_, _) => Refresh();
            MouseLeftButtonDown += OnDown;
            MouseLeftButtonUp += OnUp;
            MouseRightButtonUp += (_, _) => _session.Cancel();
            KeyDown += OnKey;
            // Moving between displays deactivates one overlay just before activating the next; only cancel
            // when focus really left the selector (e.g. Alt+Tab).
            Deactivated += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
            {
                if (!_closing && !_session_HasActiveOverlay()) _session.Cancel();
            });
        }

        private bool _session_HasActiveOverlay() =>
            Application.Current.Windows.OfType<Overlay>().Any(o => o.IsActive);

        private static Border Pill() => new()
        {
            Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x20, 0x20, 0x24)), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 4, 8, 5), Visibility = Visibility.Collapsed,
        };

        private void Place()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, _monitor.Left, _monitor.Top, _monitor.Width, _monitor.Height, Native.SWP_SHOWWINDOW);
        }

        private double Scale => Math.Max(0.1, VisualTreeHelper.GetDpi(this).DpiScaleX);

        private Point ToDip(int x, int y) => new((x - _monitor.Left) / Scale, (y - _monitor.Top) / Scale);

        private static Native.POINT CursorPos()
        {
            Native.GetCursorPos(out var p);
            return p;
        }

        private Native.POINT Clamp(Native.POINT p) => new()
        {
            X = Math.Clamp(p.X, _monitor.Left, _monitor.Right - 1),
            Y = Math.Clamp(p.Y, _monitor.Top, _monitor.Bottom - 1),
        };

        private void Refresh()
        {
            var c = Clamp(CursorPos());
            Native.RECT? hole = null;
            if (_dragStart is { } s)
                hole = new Native.RECT { Left = Math.Min(s.X, c.X), Top = Math.Min(s.Y, c.Y), Right = Math.Max(s.X, c.X) + 1, Bottom = Math.Max(s.Y, c.Y) + 1 };
            else if (_session.Mode == SelectMode.Area && _session.WindowAt(c.X, c.Y) is { } w)
                hole = w;

            var full = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight));
            if (hole is { } h)
            {
                var tl = ToDip(h.Left, h.Top);
                var br = ToDip(h.Right, h.Bottom);
                var r = new Rect(tl, br);
                _dim.Data = new CombinedGeometry(GeometryCombineMode.Exclude, full, new RectangleGeometry(r));
                _frame.Visibility = Visibility.Visible;
                _frame.Width = r.Width;
                _frame.Height = r.Height;
                Canvas.SetLeft(_frame, r.X);
                Canvas.SetTop(_frame, r.Y);
                _sizeLabel.Child = new TextBlock { Text = $"{h.Width} × {h.Height}", Foreground = Brushes.White, FontSize = 12 };
                _sizeLabel.Visibility = Visibility.Visible;
                Canvas.SetLeft(_sizeLabel, r.X);
                Canvas.SetTop(_sizeLabel, r.Y > 30 ? r.Y - 28 : r.Bottom + 4);
            }
            else
            {
                _dim.Data = _session.Mode == SelectMode.Point ? Geometry.Empty : full;
                _frame.Visibility = Visibility.Collapsed;
                _sizeLabel.Visibility = Visibility.Collapsed;
            }

            // hint at the top center
            _hint.Visibility = Visibility.Visible;
            _hint.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(_hint, (ActualWidth - _hint.DesiredSize.Width) / 2);
            Canvas.SetTop(_hint, 24);

            UpdateMagnifier(c);
        }

        private void UpdateMagnifier(Native.POINT c)
        {
            var frozen = _session.Frozen;
            int half = MagnifierPixels / 2;
            int fx = c.X - _session.Virtual.X - half, fy = c.Y - _session.Virtual.Y - half;
            int cx = Math.Clamp(fx, 0, frozen.PixelWidth - MagnifierPixels), cy = Math.Clamp(fy, 0, frozen.PixelHeight - MagnifierPixels);
            _zoom.Source = new CroppedBitmap(frozen, new Int32Rect(cx, cy, MagnifierPixels, MagnifierPixels));
            // keep the crosshair on the real pixel near screen edges
            double cell = MagnifierSize / MagnifierPixels;
            Canvas.SetLeft(_zoom, (cx - fx) * cell);
            Canvas.SetTop(_zoom, (cy - fy) * cell);
            var (r, g, b) = ScreenCapture.PixelAt(frozen, c.X - _session.Virtual.X, c.Y - _session.Virtual.Y);
            _magnifierText.Text = $"{ColorFormats.Hex(r, g, b)}   {c.X - _monitor.Left}, {c.Y - _monitor.Top}";

            var p = ToDip(c.X, c.Y);
            _magnifier.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double w = _magnifier.DesiredSize.Width, h = _magnifier.DesiredSize.Height;
            double left = p.X + 22 + w > ActualWidth ? p.X - 22 - w : p.X + 22;
            double top = p.Y + 22 + h > ActualHeight ? p.Y - 22 - h : p.Y + 22;
            Canvas.SetLeft(_magnifier, left);
            Canvas.SetTop(_magnifier, top);
        }

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            if (_session.Mode == SelectMode.Point) return;
            _dragStart = Clamp(CursorPos());
            CaptureMouse();
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            var c = Clamp(CursorPos());
            ReleaseMouseCapture();
            if (_session.Mode == SelectMode.Point)
            {
                _session.Finish(c.X, c.Y, 1, 1, _device);
                return;
            }
            if (_dragStart is { } s && (Math.Abs(c.X - s.X) > 4 || Math.Abs(c.Y - s.Y) > 4))
            {
                _session.Finish(Math.Min(s.X, c.X), Math.Min(s.Y, c.Y), Math.Abs(c.X - s.X) + 1, Math.Abs(c.Y - s.Y) + 1, _device);
                return;
            }
            _dragStart = null;
            if (_session.WindowAt(c.X, c.Y) is { } w) _session.Finish(w.Left, w.Top, w.Width, w.Height, _device);
            else WholeDisplay();
        }

        private void WholeDisplay() => _session.Finish(_monitor.Left, _monitor.Top, _monitor.Width, _monitor.Height, _device);

        private void OnKey(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Escape: _session.Cancel(); break;
                case Key.Space when _session.Mode == SelectMode.Area: WholeDisplay(); break;
                case Key.Enter when _session.Mode == SelectMode.Point:
                    var c = Clamp(CursorPos());
                    _session.Finish(c.X, c.Y, 1, 1, _device);
                    break;
                case Key.Left or Key.Right or Key.Up or Key.Down:
                    // nudge the pointer by one pixel for precise picking
                    var p = CursorPos();
                    int dx = e.Key == Key.Left ? -1 : e.Key == Key.Right ? 1 : 0, dy = e.Key == Key.Up ? -1 : e.Key == Key.Down ? 1 : 0;
                    SetCursorPos(p.X + dx, p.Y + dy);
                    Refresh();
                    break;
                default: return;
            }
            e.Handled = true;
        }

        public void CloseQuietly()
        {
            _closing = true;
            Close();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    }
}
