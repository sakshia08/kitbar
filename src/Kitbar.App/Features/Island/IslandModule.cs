// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Microsoft.Win32;

namespace Kitbar.App.Features.Island;

public sealed class IslandSettings
{
    /// <summary>Primary or All.</summary>
    public string Displays { get; set; } = "Primary";
    public bool ExpandOnHover { get; set; } = true;
    public bool HideInFullscreen { get; set; } = true;
    public bool ShowWhenIdle { get; set; } = true;
    public string Shortcut { get; set; } = "Ctrl+Alt+Win+O";
}

/// <summary>
/// A pill at the top of the screen (like a phone's dynamic island) showing what's going on — music, timers,
/// downloads, agents — that opens into a panel of tabs. Extensions plug in through <see cref="IIslandExtension"/>.
/// </summary>
public sealed class IslandModule(FeatureContext ctx) : FeatureModule<IslandSettings>(ctx, "island"), ICommandProvider
{
    public const string MusicKey = "music";

    private readonly List<IslandWindow> _windows = new();
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private int _ticks;

    public MediaSession? Media { get; private set; }
    internal bool Settings_ExpandOnHover => Settings.ExpandOnHover;
    internal bool GesturesOn => Has("islandGestures");
    internal bool EqualizerOn => Has("islandEqualizer");
    private bool Has(string id) => Ctx.Running().Any(m => m.Id == id);

    protected override void OnStart()
    {
        _ = InitMediaAsync();
        BuildWindows();
        _tick.Tick += OnTick;
        _tick.Start();
        SystemEvents.DisplaySettingsChanged += OnDisplays;
        Track(() => { _tick.Stop(); _tick.Tick -= OnTick; SystemEvents.DisplaySettingsChanged -= OnDisplays; });
        Hotkey(Settings.Shortcut, () => _windows.FirstOrDefault()?.Toggle());
    }

    protected override void OnStop()
    {
        foreach (var w in _windows) w.Close();
        _windows.Clear();
        _mediaGeneration++;
        if (Media is { } m) { m.Changed -= Refresh; m.Dispose(); }
        Media = null;
    }

    private int _mediaGeneration;

    private async Task InitMediaAsync()
    {
        int gen = ++_mediaGeneration;
        var media = await MediaSession.CreateAsync(Ctx.Dispatcher);
        if (!IsRunning || gen != _mediaGeneration) { media.Dispose(); return; }
        Media = media;
        media.Changed += Refresh;
        Refresh();
    }

    private void OnDisplays(object? sender, EventArgs e) => Ctx.Dispatcher.BeginInvoke(() => { if (IsRunning) BuildWindows(); });

    private void BuildWindows()
    {
        foreach (var w in _windows) w.Close();
        _windows.Clear();
        foreach (var monitor in WindowInfo.Monitors())
        {
            var info = WindowInfo.Info(monitor);
            bool primary = (info.dwFlags & 1) != 0;
            if (Settings.Displays != "All" && !primary) continue;
            var w = new IslandWindow(this, info.rcMonitor, info.szDevice);
            _windows.Add(w);
            w.Show();
        }
        Refresh();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        Refresh();
        if (++_ticks % 2 == 0 && Settings.HideInFullscreen) HideOverFullscreen();
    }

    // ---- activities

    private IEnumerable<IIslandExtension> Extensions => Ctx.Running().OfType<IIslandExtension>();

    private List<IslandActivity> Activities()
    {
        var list = new List<IslandActivity>();
        if (Media?.State is { } m && (m.Playing || m.CurrentPosition > TimeSpan.Zero))
        {
            var text = m.Artist.Length > 0 ? $"{m.Title} · {m.Artist}" : m.Title;
            list.Add(new IslandActivity(MusicKey, m.Playing ? 60 : 20, m.Playing ? "▶" : "⏸", text,
                Progress: m.Duration > TimeSpan.Zero ? m.CurrentPosition / m.Duration : null, OpenSection: "Now playing"));
        }
        foreach (var ext in Extensions)
        {
            try { list.AddRange(ext.Activities()); }
            catch (Exception ex) { Log.Error("Island activity failed", ex); }
        }
        return list;
    }

    private void Refresh()
    {
        if (!IsRunning || _windows.Count == 0) return;
        var all = Activities().OrderByDescending(a => a.Priority).ToList();
        var top = all.FirstOrDefault();
        CompanionFace.Mood? mood = null;
        if (Has("islandCompanion"))
            mood = all.Any(a => a.Alert) ? CompanionFace.Mood.Alert
                : Media?.State?.Playing == true ? CompanionFace.Mood.Happy
                : IdleSeconds() > 300 ? CompanionFace.Mood.Sleepy : CompanionFace.Mood.Calm;
        // the companion takes the pill when nothing else is happening
        foreach (var w in _windows)
        {
            w.ShowActivity(top, Math.Max(0, all.Count - 1), Media?.State, mood);
            if (!w.Expanded && top is null && mood is null && !Settings.ShowWhenIdle) w.Opacity = 0; else w.Opacity = 1;
        }
    }

    /// <summary>Tabs for the expanded island: "Now playing" first, then extensions in their order.</summary>
    internal List<(string Title, Func<FrameworkElement?> Create)> Sections()
    {
        var list = new List<(string, Func<FrameworkElement?>)> { ("Now playing", () => new NowPlayingSection(this)) };
        foreach (var ext in Extensions.Where(e => e.SectionTitle is not null).OrderBy(e => e.SectionOrder))
        {
            var e = ext;
            list.Add((e.SectionTitle!, e.CreateSection));
        }
        return list;
    }

    // ---- fullscreen apps (games, videos, presentations) hide the island on their display

    private void HideOverFullscreen()
    {
        var fg = Native.GetForegroundWindow();
        Native.RECT? full = null;
        if (fg != IntPtr.Zero && !WindowInfo.IsShellWindow(fg))
        {
            Native.GetWindowThreadProcessId(fg, out var pid);
            if (pid != (uint)Environment.ProcessId)
            {
                Native.GetWindowRect(fg, out var r);
                var m = WindowInfo.MonitorOf(fg).rcMonitor;
                // A maximized window (e.g. with an auto-hiding taskbar) isn't "full screen"; games, videos and
                // F11 browsers are not in the maximized state.
                if (!Native.IsZoomed(fg) && r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom) full = m;
            }
        }
        foreach (var w in _windows)
        {
            bool hide = full is { } f && w.MonitorRect.Left == f.Left && w.MonitorRect.Top == f.Top;
            var v = hide ? Visibility.Hidden : Visibility.Visible;
            if (w.Visibility != v) w.Visibility = v;
        }
    }

    private static double IdleSeconds()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref info) ? (Environment.TickCount - (int)info.dwTime) / 1000.0 : 0;
    }

    [StructLayout(LayoutKind.Sequential)] private struct LASTINPUTINFO { public uint cbSize, dwTime; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    // ---- UI

    public IEnumerable<CommandItem> Commands() =>
    [
        new("Open Dynamic Island", Settings.Shortcut, _ => { if (_windows.FirstOrDefault() is { Expanded: false } w) w.Toggle(); }, Id: "island.open"),
        new("Play / pause (island)", "Media", _ => Media?.PlayPause(), Id: "island.playpause"),
    ];

    public override FrameworkElement CreateTile() => Ui.Stack(
        Ui.Wrap(Ui.Button("Open island", () => { if (_windows.FirstOrDefault() is { Expanded: false } w) w.Toggle(); }, accent: true)),
        Ui.Muted($"Hover the pill at the top of the screen, or press {Settings.Shortcut}."));

    public override FrameworkElement CreateSettings()
    {
        var hk = new HotkeyBox(Settings.Shortcut);
        hk.HotkeyChanged += s => { Settings.Shortcut = s; SaveAndRestart(); };
        return Ui.Stack(
            Ui.Card(Ui.Stack(
                Ui.Row("Show on", Ui.Combo(["Primary", "All"], Settings.Displays, d => d == "All" ? "Every display" : "Main display", d => { Settings.Displays = d; SaveSettings(); BuildWindows(); })),
                Ui.Toggle("Open when the pointer rests on it", Settings.ExpandOnHover, v => { Settings.ExpandOnHover = v; SaveSettings(); }),
                Ui.Toggle("Hide while a full-screen app is in front", Settings.HideInFullscreen, v => { Settings.HideInFullscreen = v; SaveSettings(); if (!v) foreach (var w in _windows) w.Visibility = Visibility.Visible; }),
                Ui.Toggle("Keep a small pill visible when nothing is happening", Settings.ShowWhenIdle, v => { Settings.ShowWhenIdle = v; SaveSettings(); }),
                Ui.Row("Open / close", hk))),
            Ui.Muted("Add more to the island in Features → Dynamic Island: timer, calendar, downloads, accessories, AI agents, lyrics, watch and more."));
    }
}

/// <summary>Built-in "Now playing" tab: cover, title, seekable progress and controls.</summary>
internal sealed class NowPlayingSection : Grid
{
    private readonly IslandModule _module;
    private readonly Image _art = new() { Width = 120, Height = 120, Stretch = Stretch.UniformToFill };
    private readonly TextBlock _title = IslandStyle.Label("", 17, bold: true);
    private readonly TextBlock _artist = IslandStyle.Label("", 13, color: IslandStyle.Muted);
    private readonly TextBlock _app = IslandStyle.Label("", 11, color: IslandStyle.Muted);
    private readonly Slider _position = new() { Minimum = 0, Maximum = 1, IsMoveToPointEnabled = true, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _elapsed = IslandStyle.Label("", 11, color: IslandStyle.Muted);
    private readonly TextBlock _remaining = IslandStyle.Label("", 11, color: IslandStyle.Muted);
    private readonly Button _play;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    public NowPlayingSection(IslandModule module)
    {
        _module = module;
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        var artFrame = new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, Background = IslandStyle.Card, Width = 120, Height = 120, Child = _art, VerticalAlignment = VerticalAlignment.Top };
        artFrame.Clip = new RectangleGeometry(new Rect(0, 0, 120, 120), 10, 10);
        Children.Add(artFrame);

        _play = Icon("", () => _module.Media?.PlayPause(), 20);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        controls.Children.Add(Icon("", () => _module.Media?.Previous(), 16));
        controls.Children.Add(_play);
        controls.Children.Add(Icon("", () => _module.Media?.Next(), 16));
        var times = new DockPanel();
        DockPanel.SetDock(_remaining, Dock.Right);
        times.Children.Add(_remaining);
        times.Children.Add(_elapsed);
        _position.PreviewMouseLeftButtonUp += (_, _) =>
        {
            if (_module.Media?.State is { CanSeek: true, Duration.TotalSeconds: > 0 } s) _module.Media.Seek(s.Duration * _position.Value);
        };
        var info = new StackPanel { Margin = new Thickness(16, 2, 0, 0), Children = { _title, _artist, _app, _position, times, controls } };
        SetColumn(info, 1);
        Children.Add(info);

        _timer.Tick += (_, _) => Update();
        Loaded += (_, _) => { Update(); _timer.Start(); if (_module.Media is { } m) m.Changed += Update; };
        Unloaded += (_, _) => { _timer.Stop(); if (_module.Media is { } m) m.Changed -= Update; };
    }

    private static Button Icon(string glyph, Action click, double size)
    {
        var b = IslandStyle.Button(glyph, click, size);
        b.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        b.Background = Brushes.Transparent;
        b.Padding = new Thickness(12, 6, 12, 6);
        return b;
    }

    private void Update()
    {
        var s = _module.Media?.State;
        if (s is null)
        {
            _title.Text = "Nothing playing";
            _artist.Text = "Play music or a video in any app (Spotify, a browser, Media Player…).";
            _artist.TextWrapping = TextWrapping.Wrap;
            _app.Text = "";
            _art.Source = null;
            _position.Visibility = Visibility.Hidden;
            _elapsed.Text = _remaining.Text = "";
            return;
        }
        _title.Text = s.Title;
        _artist.Text = string.Join(" — ", new[] { s.Artist, s.Album }.Where(x => x.Length > 0));
        _app.Text = s.AppName;
        _art.Source = s.Art;
        _play.Content = s.Playing ? "" : "";
        bool hasTime = s.Duration > TimeSpan.Zero;
        _position.Visibility = hasTime ? Visibility.Visible : Visibility.Hidden;
        _position.IsEnabled = s.CanSeek;
        if (hasTime && !_position.IsMouseCaptureWithin)
        {
            var pos = s.CurrentPosition;
            _position.Value = Math.Clamp(pos / s.Duration, 0, 1);
            _elapsed.Text = Format(pos);
            _remaining.Text = "-" + Format(s.Duration - pos);
        }
    }

    private static string Format(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
}
