// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Kitbar.App.Interop;

namespace Kitbar.App.Features.Island;

/// <summary>
/// The island on one display: a black pill at the top center that grows into a panel with tabs.
/// The window itself is a fixed transparent area; only the pill is visible and clickable.
/// </summary>
internal sealed class IslandWindow : Window
{
    public const double WinWidth = 640, WinHeight = 380;
    private const double CollapsedHeight = 34, IdleWidth = 150, ActiveWidth = 320, ExpandedWidth = 620, ExpandedHeight = 330;

    private readonly IslandModule _module;
    private readonly Native.RECT _monitor;
    private readonly Border _pill = new()
    {
        Background = IslandStyle.Background, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
        CornerRadius = new CornerRadius(0, 0, 18, 18), Height = CollapsedHeight, Width = IdleWidth, ClipToBounds = true,
        RenderTransformOrigin = new Point(0.5, 0), RenderTransform = new ScaleTransform(1, 1),
    };
    private readonly Grid _compact = new() { Height = CollapsedHeight, Margin = new Thickness(14, 0, 14, 0) };
    private readonly ContentControl _left = new() { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _text = new() { Foreground = Brushes.White, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 0, 8, 0) };
    private readonly ContentControl _right = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _progress = new() { Height = 2, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Background = IslandStyle.Accent, Width = 0 };
    private readonly DockPanel _expanded = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(16, 10, 16, 12) };
    private readonly WrapPanel _tabs = new() { Margin = new Thickness(0, 0, 0, 8) }; // wraps when many extensions are on
    private readonly ContentControl _section = new();
    private readonly DispatcherTimer _hover = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly DispatcherTimer _leave = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly EqualizerBars _bars = new();
    private readonly CompanionFace _face = new();
    private readonly Image _art = new() { Width = 24, Height = 24, Stretch = Stretch.UniformToFill, Clip = new RectangleGeometry(new Rect(0, 0, 24, 24), 5, 5) };
    private readonly TextBlock _glyph = new() { FontSize = 15, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Segoe UI Emoji, Segoe Fluent Icons, Segoe UI") };
    private string _activeTab = "Now playing";
    private string? _lastAlertKey;
    private IslandActivity? _top;
    private long _lastSwipe;
    private int _swipe;

    public bool Expanded { get; private set; }
    public string Monitor { get; }
    internal Native.RECT MonitorRect => _monitor;

    public IslandWindow(IslandModule module, Native.RECT monitor, string device)
    {
        _module = module;
        _monitor = monitor;
        Monitor = device;
        Title = "Dynamic Island";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Width = WinWidth;
        Height = WinHeight;
        Left = -10000;

        _compact.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _compact.ColumnDefinitions.Add(new ColumnDefinition());
        _compact.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_text, 1);
        Grid.SetColumn(_right, 2);
        _compact.Children.Add(_left);
        _compact.Children.Add(_text);
        _compact.Children.Add(_right);
        RenderOptions.SetBitmapScalingMode(_art, BitmapScalingMode.HighQuality);

        DockPanel.SetDock(_tabs, Dock.Top);
        _expanded.Children.Add(_tabs);
        _expanded.Children.Add(_section);

        var content = new Grid();
        content.Children.Add(_compact);
        content.Children.Add(_expanded);
        content.Children.Add(_progress);
        _pill.Child = content;
        Content = new Grid { Children = { _pill } };

        _hover.Tick += (_, _) => { _hover.Stop(); if (_module.Settings_ExpandOnHover) SetExpanded(true); };
        _leave.Tick += (_, _) =>
        {
            _leave.Stop();
            if (_pill.IsMouseOver || IsKeyboardFocusWithin && Keyboard.FocusedElement is TextBox) return;
            SetExpanded(false);
        };
        _pill.MouseEnter += (_, _) => { _leave.Stop(); if (!Expanded) _hover.Start(); };
        _pill.MouseLeave += (_, _) => { _hover.Stop(); if (Expanded) _leave.Start(); };
        _pill.MouseLeftButtonUp += (_, e) =>
        {
            if (Expanded) return;
            e.Handled = true;
            if (_top?.OpenSection is { } s) _activeTab = s;
            SetExpanded(true);
        };
        _pill.MouseWheel += (_, e) =>
        {
            if (!_module.GesturesOn) return;
            SetExpanded(e.Delta < 0);
            e.Handled = true;
        };
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_TOOLWINDOW));
            HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
            Place();
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place);
        Deactivated += (_, _) => { if (Expanded && !_pill.IsMouseOver) SetExpanded(false); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) SetExpanded(false); };
    }

    /// <summary>Two-finger sideways swipe (horizontal wheel) over the island changes tracks.</summary>
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_MOUSEHWHEEL = 0x020E;
        if (msg == WM_MOUSEHWHEEL && _module.GesturesOn && _module.Media?.State is not null)
        {
            short delta = (short)((long)wParam >> 16);
            var now = Environment.TickCount64;
            if (now - _lastSwipe > 700) _swipe = 0; // a new gesture
            _swipe += delta;
            if (Math.Abs(_swipe) >= 120 && now - _lastSwipe > 700)
            {
                if (_swipe > 0) _module.Media.Next(); else _module.Media.Previous();
                _lastSwipe = now; // one track per gesture
                _swipe = 0;
            }
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void Place()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        GetDpiForMonitor(Native.MonitorFromPoint(new Native.POINT { X = _monitor.Left + 1, Y = _monitor.Top + 1 }, Native.MONITOR_DEFAULTTONEAREST), 0, out uint dpi, out _);
        int w = (int)Math.Round(WinWidth * dpi / 96.0), h = (int)Math.Round(WinHeight * dpi / 96.0);
        int x = _monitor.Left + (_monitor.Width - w) / 2;
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, _monitor.Top, w, h, Native.SWP_NOACTIVATE);
    }

    public void Toggle()
    {
        SetExpanded(!Expanded);
        if (Expanded) Activate(); // so Esc and clicking elsewhere close it again
    }

    public void SetExpanded(bool expanded)
    {
        if (expanded == Expanded) return;
        Expanded = expanded;
        if (expanded)
        {
            BuildTabs();
            _compact.Visibility = Visibility.Collapsed;
            _progress.Visibility = Visibility.Collapsed;
            _expanded.Visibility = Visibility.Visible;
            _pill.CornerRadius = new CornerRadius(0, 0, 26, 26);
            Animate(ExpandedWidth, ExpandedHeight);
        }
        else
        {
            _section.Content = null;
            _expanded.Visibility = Visibility.Collapsed;
            _compact.Visibility = Visibility.Visible;
            _progress.Visibility = Visibility.Visible;
            _pill.CornerRadius = new CornerRadius(0, 0, 18, 18);
            Animate(_top is null ? IdleWidth : ActiveWidth, CollapsedHeight);
        }
    }

    private double _targetW = IdleWidth, _targetH = CollapsedHeight;

    private void Animate(double width, double height)
    {
        if (width == _targetW && height == _targetH) return;
        _targetW = width;
        _targetH = height;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var d = TimeSpan.FromMilliseconds(200);
        _pill.BeginAnimation(WidthProperty, new DoubleAnimation(width, d) { EasingFunction = ease });
        _pill.BeginAnimation(HeightProperty, new DoubleAnimation(height, d) { EasingFunction = ease });
    }

    private void BuildTabs()
    {
        _tabs.Children.Clear();
        var sections = _module.Sections();
        if (!sections.Any(s => s.Title == _activeTab)) _activeTab = sections.First().Title;
        foreach (var (title, create) in sections)
        {
            var tab = IslandStyle.Button(title, () => { }, 12);
            tab.Background = title == _activeTab ? IslandStyle.Card : Brushes.Transparent;
            tab.Foreground = title == _activeTab ? IslandStyle.Text : IslandStyle.Muted;
            tab.Padding = new Thickness(9, 3, 9, 4);
            tab.Margin = new Thickness(0, 0, 2, 2);
            tab.Click += (_, _) => { _activeTab = title; BuildTabs(); };
            _tabs.Children.Add(tab);
            if (title == _activeTab)
            {
                FrameworkElement? content;
                try { content = create(); }
                catch (Exception ex) { Services.Log.Error($"Island section {title} failed", ex); content = IslandStyle.Label("Couldn't show this section.", color: IslandStyle.Muted); }
                _section.Content = content;
            }
        }
    }

    /// <summary>Refreshes the collapsed pill. Called by the module about twice a second.</summary>
    public void ShowActivity(IslandActivity? top, int others, MediaState? media, CompanionFace.Mood? mood)
    {
        _top = top;
        if (Expanded) return;
        if (top is null)
        {
            _text.Text = "";
            _right.Content = null;
            if (mood is { } m) { _face.SetMood(m); _left.Content = _face; } else _left.Content = null;
            _progress.Width = 0;
            Animate(IdleWidth, CollapsedHeight);
            return;
        }
        if (top.Key == IslandModule.MusicKey && media?.Art is { } art)
        {
            _art.Source = art;
            _left.Content = _art;
        }
        else
        {
            _glyph.Text = top.Glyph;
            _glyph.Foreground = top.Accent ?? Brushes.White;
            _left.Content = _glyph;
        }
        _text.Text = top.Text;
        if (top.Key.StartsWith(IslandModule.MusicKey) && _module.EqualizerOn)
        {
            _bars.Active = media?.Playing == true;
            _right.Content = _bars;
        }
        else _right.Content = others > 0 ? new TextBlock { Text = $"+{others}", Foreground = IslandStyle.Muted, FontSize = 11 } : null;
        _progress.Width = top.Progress is double p ? Math.Clamp(p, 0, 1) * ActiveWidth : 0;
        _progress.Background = top.Accent ?? IslandStyle.Accent;
        Animate(ActiveWidth, CollapsedHeight);
        if (top.Alert && top.Key != _lastAlertKey) Pulse();
        _lastAlertKey = top.Alert ? top.Key : null;
    }

    private void Pulse()
    {
        var scale = (ScaleTransform)_pill.RenderTransform;
        var anim = new DoubleAnimation(1, 1.08, TimeSpan.FromMilliseconds(160)) { AutoReverse = true, RepeatBehavior = new RepeatBehavior(3) };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
}
