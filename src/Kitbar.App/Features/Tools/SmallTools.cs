// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kitbar.App.Features.CommandBar;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Microsoft.Win32;

namespace Kitbar.App.Features.Tools;

// ======================= Quit apps =======================

public sealed class QuitAppsSettings
{
    /// <summary>Process names never closed by "Quit all".</summary>
    public string KeepApps { get; set; } = "explorer";
}

/// <summary>See open apps in one list and close them one by one, all at once, or all but the one in front.</summary>
public sealed class QuitAppsModule(FeatureContext ctx) : FeatureModule<QuitAppsSettings>(ctx, "quitApps"), ICommandProvider
{
    protected override void OnStart()
    {
        _track = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _track.Tick += (_, _) => TrackFront();
        _track.Start();
    }

    private static List<(string Process, List<OpenWindow> Windows)> Apps() =>
        WindowList.Read().GroupBy(w => w.Process, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, g.ToList())).OrderBy(a => a.Key, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Asks politely (like clicking ✕), so apps can offer to save first.</summary>
    private static void Close(IEnumerable<OpenWindow> windows)
    {
        foreach (var w in windows) Native.PostMessageW(w.Handle, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
    }

    private bool Kept(string process) => Settings.KeepApps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Any(k => k.Equals(process, StringComparison.OrdinalIgnoreCase));

    private IntPtr _lastOtherWindow;

    protected override void OnStop() => _track?.Stop();

    private DispatcherTimer? _track;

    /// <summary>Remembers the last app in front that isn't Kitbar, so the tile's "All but front" keeps the right one.</summary>
    private void TrackFront()
    {
        var fg = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(fg, out var pid);
        if (fg != IntPtr.Zero && pid != (uint)Environment.ProcessId && !WindowInfo.IsShellWindow(fg)) _lastOtherWindow = fg;
    }

    private void QuitAll(bool exceptFront, IntPtr front = default)
    {
        if (front == IntPtr.Zero) front = _lastOtherWindow;
        Native.GetWindowThreadProcessId(front, out var frontPid);
        string? frontName = null;
        if (frontPid != 0)
            try { frontName = System.Diagnostics.Process.GetProcessById((int)frontPid).ProcessName; } catch (ArgumentException) { }
        if (exceptFront && frontName is null) { Osd.Show("Couldn't tell which app is in front"); return; }
        var targets = Apps().Where(a => !Kept(a.Process) && !(exceptFront && a.Process.Equals(frontName, StringComparison.OrdinalIgnoreCase))).ToList();
        if (targets.Count == 0) { Osd.Show("Nothing to close"); return; }
        if (MessageBox.Show($"Close {targets.Count} app(s){(exceptFront ? $" (keeping {frontName})" : "")}?\n\n{string.Join(", ", targets.Select(t => t.Process))}\n\nApps with unsaved work will ask first.",
                AppInfo.Name, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        foreach (var t in targets) Close(t.Windows);
        NotifyUpdated();
    }

    public IEnumerable<CommandItem> Commands() =>
    [
        new("Quit all apps", "Closes every open app (they can still ask to save)", _ => QuitAll(false), Id: "quitApps.all"),
        new("Quit all apps but this one", "Keeps the app in front", target => QuitAll(true, target), Id: "quitApps.allButFront"),
    ];

    public override FrameworkElement CreateTile()
    {
        var list = new StackPanel();
        return Bind(Ui.Stack(list, Ui.Spacer(4), Ui.Wrap(Ui.Button("Quit all", () => QuitAll(false)), Ui.Button("All but front", () => QuitAll(true)))), () =>
        {
            list.Children.Clear();
            foreach (var (process, windows) in Apps().Take(12))
            {
                var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
                var quit = Ui.Button("Quit", () => { Close(windows); Task.Delay(800).ContinueWith(_ => NotifyUpdated()); });
                quit.Padding = new Thickness(8, 1, 8, 2);
                quit.Margin = new Thickness(6, 0, 0, 0);
                DockPanel.SetDock(quit, Dock.Right);
                row.Children.Add(quit);
                var label = Ui.Label(windows.Count > 1 ? $"{process} ({windows.Count} windows)" : $"{process} — {windows[0].Title}");
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                label.TextWrapping = TextWrapping.NoWrap;
                row.Children.Add(label);
                list.Children.Add(row);
            }
        });
    }

    public override FrameworkElement CreateSettings()
    {
        var keep = new TextBox { Text = Settings.KeepApps, MinWidth = 260 };
        keep.LostFocus += (_, _) => { Settings.KeepApps = keep.Text; SaveSettings(); };
        return Ui.Card(Ui.Row("Never close with \"Quit all\"", keep, "Process names, comma separated"));
    }
}

// ======================= Cleaning mode =======================

public sealed class CleaningModeSettings
{
    public string Shortcut { get; set; } = "";
    public bool BlackScreen { get; set; } = true;
    public int AutoUnlockSeconds { get; set; } = 60;
}

/// <summary>Locks the keyboard (and optionally blacks out the screens) so you can wipe them. Unlock with the mouse.</summary>
public sealed class CleaningModeModule(FeatureContext ctx) : FeatureModule<CleaningModeSettings>(ctx, "cleaningMode"), ICommandProvider
{
    private readonly List<Window> _covers = new();
    private IDisposable? _keyboard;
    private DispatcherTimer? _timer;

    protected override void OnStart() => Hotkey(Settings.Shortcut, Begin);
    protected override void OnStop() => End();

    public void Begin()
    {
        if (_keyboard is not null) return;
        // The unlock timer starts first, so the keyboard can never stay locked if anything below fails.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(10, Settings.AutoUnlockSeconds)) };
        _timer.Tick += (_, _) => End();
        _timer.Start();
        try
        {
            foreach (var monitor in WindowInfo.Monitors())
            {
                var cover = Cover(WindowInfo.Info(monitor).rcMonitor); // every screen gets its own "Done" button
                _covers.Add(cover);
                cover.Show();
            }
            // Key presses are swallowed, releases pass, so the shortcut that started this doesn't leave keys stuck.
            _keyboard = Ctx.Keyboard.Subscribe(e => e.IsDown, priority: 1000); // Ctrl+Alt+Del always works
            _covers.FirstOrDefault()?.Activate();
        }
        catch
        {
            End();
            throw;
        }
    }

    public void End()
    {
        _timer?.Stop();
        _timer = null;
        _keyboard?.Dispose();
        _keyboard = null;
        foreach (var c in _covers) c.Close();
        _covers.Clear();
    }

    private Window Cover(Native.RECT r)
    {
        var done = new Button { Content = "Done cleaning", FontSize = 18, Padding = new Thickness(24, 10, 24, 12) };
        done.Click += (_, _) => End();
        var text = new TextBlock
        {
            Text = $"Keyboard locked for cleaning. Click the button when you're done (it unlocks by itself after {Settings.AutoUnlockSeconds} s).",
            Foreground = Brushes.Gray, FontSize = 14, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 520, Margin = new Thickness(0, 0, 0, 16),
        };
        var w = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Topmost = true, ShowInTaskbar = false,
            Background = Settings.BlackScreen ? Brushes.Black : new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)),
            AllowsTransparency = !Settings.BlackScreen, Title = "Cleaning mode",
            Content = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Children = { text, done } },
        };
        w.SourceInitialized += (_, _) => Native.SetWindowPos(new WindowInteropHelper(w).Handle, Native.HWND_TOPMOST, r.Left, r.Top, r.Width, r.Height, 0);
        return w;
    }

    public IEnumerable<CommandItem> Commands() => [new("Cleaning mode", "Lock the keyboard while you wipe it", _ => Begin(), Id: "cleaningMode.start")];

    public override FrameworkElement CreateTile() => Ui.Stack(
        Ui.Wrap(Ui.Button("Start cleaning mode", Begin, accent: true)),
        Ui.Muted("Locks the keyboard; click \"Done cleaning\" to unlock."));

    public override FrameworkElement CreateSettings()
    {
        var hk = new HotkeyBox(Settings.Shortcut);
        hk.HotkeyChanged += s => { Settings.Shortcut = s; SaveAndRestart(); };
        return Ui.Card(Ui.Stack(
            Ui.Row("Shortcut", hk, "Optional"),
            Ui.Toggle("Black out the screens too", Settings.BlackScreen, v => { Settings.BlackScreen = v; SaveSettings(); }),
            Ui.Row("Unlock by itself after", Ui.Combo([30, 60, 120, 300], Settings.AutoUnlockSeconds, s => s < 60 ? $"{s} s" : $"{s / 60} min", s => { Settings.AutoUnlockSeconds = s; SaveSettings(); }))));
    }
}

// ======================= Wallpaper =======================

public sealed class WallpaperSettings
{
    public string Folder { get; set; } = "";
    /// <summary>Fill, Fit, Stretch, Center, Span.</summary>
    public string Fit { get; set; } = "Fill";
}

/// <summary>Pick a wallpaper from a folder of pictures without opening Settings.</summary>
public sealed class WallpaperModule(FeatureContext ctx) : FeatureModule<WallpaperSettings>(ctx, "wallpaper"), ICommandProvider
{
    private static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".bmp", ".webp", ".jfif"];

    protected override void OnStart() { }

    private string Folder => Settings.Folder.Length > 0 ? Settings.Folder : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

    private List<(string Path, ImageSource? Thumb)> _pictures = [];
    private DateTime _listedAt;
    private bool _listing;

    /// <summary>Cached list; refreshed in the background at most once a minute (never on the UI thread).</summary>
    private List<(string Path, ImageSource? Thumb)> Pictures()
    {
        if (!_listing && DateTime.UtcNow - _listedAt > TimeSpan.FromMinutes(1))
        {
            _listing = true;
            var folder = Folder;
            Task.Run(() => List(folder)).ContinueWith(t =>
            {
                _listing = false;
                _listedAt = DateTime.UtcNow;
                if (t.IsCompletedSuccessfully) { _pictures = t.Result; NotifyUpdated(); }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        return _pictures;
    }

    private static List<(string, ImageSource?)> List(string folder)
    {
        const FileAttributes cloudOnly = (FileAttributes)0x00400000 /* RECALL_ON_DATA_ACCESS */ | FileAttributes.Offline;
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*.*", SearchOption.TopDirectoryOnly)
                .Where(f => Extensions.Contains(f.Extension.ToLowerInvariant()) && (f.Attributes & cloudOnly) == 0)
                .OrderByDescending(f => f.LastWriteTimeUtc).Take(24)
                .Select(f => (f.FullName, Thumb(f.FullName))).ToList();
        }
        catch (Exception) { return []; }
    }

    private static ImageSource? Thumb(string path)
    {
        try
        {
            var thumb = new BitmapImage();
            thumb.BeginInit();
            thumb.UriSource = new Uri(path);
            thumb.DecodePixelWidth = 96;
            thumb.CacheOption = BitmapCacheOption.OnLoad;
            thumb.EndInit();
            thumb.Freeze();
            return thumb;
        }
        catch (Exception) { return null; }
    }

    private void Apply(string file)
    {
        var (style, tile) = Settings.Fit switch { "Fit" => ("6", "0"), "Stretch" => ("2", "0"), "Center" => ("0", "0"), "Span" => ("22", "0"), _ => ("10", "0") };
        using (var key = Registry.CurrentUser.CreateSubKey(@"Control Panel\Desktop"))
        {
            key.SetValue("WallpaperStyle", style);
            key.SetValue("TileWallpaper", tile);
        }
        if (!SystemParametersInfo(0x0014 /* SPI_SETDESKWALLPAPER */, 0, file, 0x01 | 0x02))
            Osd.Show("Couldn't set that picture as wallpaper");
        else Osd.Show("🖼 Wallpaper changed");
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, string value, uint winIni);

    public IEnumerable<CommandItem> Commands() =>
        Pictures().Take(8).Select(p => new CommandItem("Wallpaper: " + System.IO.Path.GetFileNameWithoutExtension(p.Path), "Set as desktop background", _ => Apply(p.Path), "Wallpaper"));

    public override FrameworkElement CreateTile()
    {
        var grid = new WrapPanel();
        return Bind(Ui.Stack(grid, Ui.Muted($"From {Folder}")), () =>
        {
            grid.Children.Clear();
            foreach (var (path, thumb) in Pictures().Take(9))
            {
                if (thumb is null) continue;
                var b = new Button
                {
                    Width = 100, Height = 62, Margin = new Thickness(0, 0, 4, 4), Padding = new Thickness(2), ToolTip = System.IO.Path.GetFileName(path),
                    Content = new Image { Source = thumb, Stretch = Stretch.UniformToFill },
                };
                b.Click += (_, _) => Run(() => Apply(path));
                grid.Children.Add(b);
            }
            if (grid.Children.Count == 0) grid.Children.Add(Ui.Muted("No pictures in this folder. Choose one in Settings."));
        });
    }

    public override FrameworkElement CreateSettings()
    {
        var folder = Ui.Label(Folder);
        return Ui.Card(Ui.Stack(
            Ui.Row("Pictures folder", Ui.Horizontal(folder, new Border { Width = 8 }, Ui.Button("Change…", () =>
            {
                var dlg = new OpenFolderDialog { InitialDirectory = Folder };
                if (dlg.ShowDialog() == true) { Settings.Folder = dlg.FolderName; SaveSettings(); folder.Text = Folder; _listedAt = default; Pictures(); }
            }))),
            Ui.Row("Fit", Ui.Combo(["Fill", "Fit", "Stretch", "Center", "Span"], Settings.Fit, f => f, f => { Settings.Fit = f; SaveSettings(); }))));
    }
}
