// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Path = System.Windows.Shapes.Path;
using Ellipse = System.Windows.Shapes.Ellipse;

namespace Kitbar.App.Features.Launcher;

public sealed class RadialMenuSettings
{
    public string Shortcut { get; set; } = "Ctrl+Alt+Win+Space";
    /// <summary>None, Middle, Back or Forward: hold that mouse button to open the wheel, release over a slice to run it.</summary>
    public string MouseTrigger { get; set; } = "None";
    public List<LauncherItem> Items { get; set; } =
    [
        LauncherItem.Command("screenshot.area"), LauncherItem.Command("screenOCR.capture"), LauncherItem.Command("colorPicker.pick"),
        LauncherItem.Command("scratchpad.open"), LauncherItem.Command("media.playpause"), LauncherItem.Command("media.next"),
        LauncherItem.Command("micMute.toggle"), LauncherItem.Command("quickToggles.lock"),
    ];
}

/// <summary>A wheel of favorite actions around the pointer.</summary>
public sealed class RadialMenuModule(FeatureContext ctx) : FeatureModule<RadialMenuSettings>(ctx, "radialMenu"), ICommandProvider
{
    private RadialWindow? _window;
    // mouse-trigger state (hook thread)
    // 0 idle, 1 holding, 2 opened, 3 released (hook thread + timer thread)
    private int _hold;
    private Timer? _holdTimer;

    protected override void OnStart()
    {
        CommandBar.AppIndex.Shared.Refresh();
        Hotkey(Settings.Shortcut, () => Open(holdMode: false));
        if (Settings.MouseTrigger != "None") Track(Ctx.Mouse.Subscribe(OnMouse, priority: 60));
    }

    protected override void OnStop()
    {
        _holdTimer?.Dispose();
        _window?.Close();
        _window = null;
    }

    public void Open(bool holdMode)
    {
        _window?.Close();
        var target = Native.GetForegroundWindow();
        _window = new RadialWindow(Settings.Items.Take(12).ToList(), i => ActionLibrary.LabelFor(i, Ctx), i => ActionLibrary.Run(i, Ctx, target), holdMode);
        _window.Closed += (_, _) => _window = null;
        _window.Show();
        _window.Activate();
    }

    // ---- hold a mouse button to open (hook thread)

    private int TriggerButton => Settings.MouseTrigger switch { "Middle" => 0, "Back" => 1, "Forward" => 2, _ => -1 };

    private bool IsTrigger(MouseEvent e, bool down)
    {
        int b = TriggerButton;
        if (b == 0) return e.Message == (down ? Native.WM_MBUTTONDOWN : Native.WM_MBUTTONUP);
        if (b is 1 or 2) return e.Message == (down ? Native.WM_XBUTTONDOWN : Native.WM_XBUTTONUP) && e.Data == b;
        return false;
    }

    private bool OnMouse(MouseEvent e)
    {
        if (e.IsInjected) return false;
        if (IsTrigger(e, down: true))
        {
            if (WindowInfo.IsProtectedFromUs(WindowInfo.RootAt(e.X, e.Y))) return false;
            Volatile.Write(ref _hold, 1);
            _holdTimer?.Dispose();
            _holdTimer = new Timer(_ =>
            {
                if (Interlocked.CompareExchange(ref _hold, 2, 1) == 1) Ctx.Dispatcher.BeginInvoke(() => Open(holdMode: true));
            }, null, 250, Timeout.Infinite);
            return true;
        }
        if (IsTrigger(e, down: false))
        {
            int was = Interlocked.Exchange(ref _hold, 0);
            if (was == 0) return false;
            _holdTimer?.Dispose();
            if (was == 2) Ctx.Dispatcher.BeginInvoke(() => _window?.RunHovered());
            else { int b = TriggerButton; InputSender.Post(() => InputSender.MouseClick(b)); } // a quick click: give it back
            return true;
        }
        return false;
    }

    public IEnumerable<CommandItem> Commands() => [new("Open radial menu", Settings.Shortcut, _ => Open(holdMode: false), Id: "radialMenu.open")];

    public override FrameworkElement CreateTile() => Ui.Stack(
        Ui.Wrap(Ui.Button("Open radial menu", () => Open(holdMode: false), accent: true)),
        Ui.Muted($"{Settings.Shortcut}{(Settings.MouseTrigger != "None" ? $" or hold the {Settings.MouseTrigger.ToLowerInvariant()} mouse button" : "")}. Number keys pick a slice."));

    public override FrameworkElement CreateSettings()
    {
        var hk = new HotkeyBox(Settings.Shortcut);
        hk.HotkeyChanged += s => { Settings.Shortcut = s; SaveAndRestart(); };
        return Ui.Stack(
            Ui.Card(Ui.Stack(
                Ui.Row("Open with", hk),
                Ui.Row("Or hold a mouse button", Ui.Combo(["None", "Middle", "Back", "Forward"], Settings.MouseTrigger,
                    m => m switch { "None" => "Off", "Middle" => "Middle button", "Back" => "Back side button", _ => "Forward side button" },
                    m => { Settings.MouseTrigger = m; SaveAndRestart(); }), "A quick click still works normally"))),
            Ui.Card(ActionLibrary.Editor(Settings.Items, Ctx, SaveSettings, 12), "Slices (up to 12, first one at the top)"));
    }
}

/// <summary>The wheel itself: hover (or move toward) a slice, click or release to run it.</summary>
internal sealed class RadialWindow : Window
{
    private const double Size = 320, Outer = 152, Inner = 46;

    private readonly List<LauncherItem> _items;
    private readonly Action<LauncherItem> _run;
    private readonly bool _holdMode;
    private readonly List<Path> _slices = new();
    private readonly TextBlock _center = new() { Foreground = Brushes.White, FontSize = 12, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Width = Inner * 1.7 };
    private readonly DispatcherTimer _track = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Func<LauncherItem, string> _label;
    private Native.POINT _origin;
    private int _hovered = -1;
    private bool _done;

    public RadialWindow(List<LauncherItem> items, Func<LauncherItem, string> label, Action<LauncherItem> run, bool holdMode)
    {
        _items = items;
        _label = label;
        _run = run;
        _holdMode = holdMode;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Width = Height = Size;
        Left = -10000;
        Title = "Radial menu";

        var canvas = new Canvas { Width = Size, Height = Size };
        var bg = new Ellipse { Width = Outer * 2 + 8, Height = Outer * 2 + 8, Fill = new SolidColorBrush(Color.FromArgb(0xE8, 0x1E, 0x1E, 0x24)) };
        Canvas.SetLeft(bg, Size / 2 - bg.Width / 2);
        Canvas.SetTop(bg, Size / 2 - bg.Height / 2);
        canvas.Children.Add(bg);
        int n = Math.Max(1, items.Count);
        double span = 360.0 / n;
        for (int i = 0; i < items.Count; i++)
        {
            double a0 = -90 - span / 2 + i * span, a1 = a0 + span;
            var slice = new Path { Data = Sector(a0 + 1, a1 - 1), Fill = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand };
            int index = i;
            slice.MouseLeftButtonUp += (_, _) => RunIndex(index);
            _slices.Add(slice);
            canvas.Children.Add(slice);
            double mid = (a0 + a1) / 2 * Math.PI / 180, r = (Outer + Inner) / 2 + 6;
            var text = new TextBlock
            {
                Text = $"{label(items[i])}", Foreground = Brushes.White, FontSize = 12, Width = 92, TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap, MaxHeight = 50, TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false,
            };
            text.Measure(new Size(92, 60));
            Canvas.SetLeft(text, Size / 2 + Math.Cos(mid) * r - 46);
            Canvas.SetTop(text, Size / 2 + Math.Sin(mid) * r - text.DesiredSize.Height / 2);
            canvas.Children.Add(text);
            var number = new TextBlock { Text = (i + 1).ToString(), Foreground = new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)), FontSize = 10, IsHitTestVisible = false };
            double rn = Outer - 12;
            Canvas.SetLeft(number, Size / 2 + Math.Cos(mid) * rn - 3);
            Canvas.SetTop(number, Size / 2 + Math.Sin(mid) * rn - 7);
            if (i < 9) canvas.Children.Add(number);
        }
        var hub = new Ellipse { Width = Inner * 2, Height = Inner * 2, Fill = new SolidColorBrush(Color.FromArgb(0xFF, 0x2B, 0x2B, 0x33)) };
        Canvas.SetLeft(hub, Size / 2 - Inner);
        Canvas.SetTop(hub, Size / 2 - Inner);
        hub.MouseLeftButtonUp += (_, _) => Close();
        canvas.Children.Add(hub);
        _center.IsHitTestVisible = false;
        canvas.Children.Add(_center);
        Content = canvas;
        UpdateCenter();

        SourceInitialized += (_, _) => PlaceAtCursor();
        _track.Tick += (_, _) => Track();
        Loaded += (_, _) => _track.Start();
        Closed += (_, _) => _track.Stop();
        Deactivated += (_, _) => { if (!_holdMode) Close(); };
        KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape) Close();
            else if (e.Key is >= System.Windows.Input.Key.D1 and <= System.Windows.Input.Key.D9) RunIndex(e.Key - System.Windows.Input.Key.D1);
            else if (e.Key is >= System.Windows.Input.Key.NumPad1 and <= System.Windows.Input.Key.NumPad9) RunIndex(e.Key - System.Windows.Input.Key.NumPad1);
            else if (e.Key == System.Windows.Input.Key.Enter && _hovered >= 0) RunIndex(_hovered);
        };
    }

    private static Geometry Sector(double a0, double a1)
    {
        Point P(double deg, double r) => new(Size / 2 + Math.Cos(deg * Math.PI / 180) * r, Size / 2 + Math.Sin(deg * Math.PI / 180) * r);
        bool large = a1 - a0 > 180;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(P(a0, Inner + 3), true, true);
            c.LineTo(P(a0, Outer), true, true);
            c.ArcTo(P(a1, Outer), new Size(Outer, Outer), 0, large, SweepDirection.Clockwise, true, true);
            c.LineTo(P(a1, Inner + 3), true, true);
            c.ArcTo(P(a0, Inner + 3), new Size(Inner + 3, Inner + 3), 0, large, SweepDirection.Counterclockwise, true, true);
        }
        g.Freeze();
        return g;
    }

    private void PlaceAtCursor()
    {
        Native.GetCursorPos(out _origin);
        var monitor = Native.MonitorFromPoint(_origin, Native.MONITOR_DEFAULTTONEAREST);
        GetDpiForMonitor(monitor, 0, out uint dpi, out _);
        int px = (int)Math.Round(Size * dpi / 96.0);
        var info = WindowInfo.Info(monitor).rcWork;
        int x = Math.Clamp(_origin.X - px / 2, info.Left, info.Right - px);
        int y = Math.Clamp(_origin.Y - px / 2, info.Top, info.Bottom - px);
        _origin = new Native.POINT { X = x + px / 2, Y = y + px / 2 };
        Native.SetWindowPos(new WindowInteropHelper(this).Handle, Native.HWND_TOPMOST, x, y, px, px, Native.SWP_NOACTIVATE);
    }

    /// <summary>Picks the slice in the pointer's direction, even outside the wheel (fast flicks work).</summary>
    private void Track()
    {
        Native.GetCursorPos(out var p);
        double dx = p.X - _origin.X, dy = p.Y - _origin.Y;
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int hovered = -1;
        if (Math.Sqrt(dx * dx + dy * dy) / dpi > Inner && _items.Count > 0)
        {
            double angle = Math.Atan2(dy, dx) * 180 / Math.PI; // -180..180, 0 = right
            double span = 360.0 / _items.Count;
            double fromTop = (angle + 90 + span / 2 + 720) % 360;
            hovered = (int)(fromTop / span) % _items.Count;
        }
        if (hovered == _hovered) return;
        _hovered = hovered;
        var accent = (Brush)Application.Current.Resources[Theme.Accent];
        for (int i = 0; i < _slices.Count; i++) _slices[i].Fill = i == hovered ? accent : Brushes.Transparent;
        UpdateCenter();
    }

    private void UpdateCenter()
    {
        _center.Text = _hovered >= 0 ? (_hovered + 1).ToString() : (_holdMode ? "Release to cancel" : "Esc");
        _center.Measure(new Size(_center.Width, double.PositiveInfinity));
        Canvas.SetLeft(_center, Size / 2 - _center.Width / 2);
        Canvas.SetTop(_center, Size / 2 - _center.DesiredSize.Height / 2);
    }

    public void RunHovered()
    {
        Track();
        if (_hovered >= 0) RunIndex(_hovered); else Close();
    }

    private void RunIndex(int index)
    {
        if (_done || index < 0 || index >= _items.Count) return;
        _done = true;
        var item = _items[index];
        Close();
        // Let the screen redraw without the wheel first, so capture tools don't photograph it.
        _ = Task.Delay(120).ContinueWith(_ => _run(item), TaskScheduler.FromCurrentSynchronizationContext());
    }

    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
}
