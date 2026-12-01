// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;

namespace Kitbar.App.Features.Island.Downloads;

public sealed class IslandDownloadsSettings
{
    /// <summary>Folder to watch; empty means the user's Downloads folder.</summary>
    public string Folder { get; set; } = "";
    /// <summary>Show "✓ name.zip" in the island for a few seconds when a download finishes.</summary>
    public bool ShowCompletedNotice { get; set; } = true;
}

/// <summary>Shows downloads in progress in the island and lists the newest files of the Downloads folder.</summary>
public sealed class IslandDownloadsModule(FeatureContext ctx)
    : FeatureModule<IslandDownloadsSettings>(ctx, "islandDownloads"), IIslandExtension
{
    private static readonly TimeSpan CompletedFor = TimeSpan.FromSeconds(8);

    private FileSystemWatcher? _watcher;
    private DispatcherTimer? _throttle, _poll;
    private string _folder = "";
    private int _generation;
    private bool _scanning, _rescan;
    private Dictionary<string, DownloadScanner.Partial> _partials = new(StringComparer.OrdinalIgnoreCase);
    private (string Name, DateTime Until)? _completed;
    private int _filesVersion;
    private string _recentKey = "";

    public string? SectionTitle => "Downloads";
    public int SectionOrder => 40;

    /// <summary>The folder being watched (the setting, or the user's Downloads folder).</summary>
    public string Folder => string.IsNullOrWhiteSpace(Settings.Folder) ? DownloadFiles.DefaultDownloadsFolder() : Settings.Folder;

    protected override void OnStart()
    {
        _generation++;
        _folder = Folder;
        _partials = new(StringComparer.OrdinalIgnoreCase);
        _completed = null;
        _throttle = new DispatcherTimer(DispatcherPriority.Background, Ctx.Dispatcher) { Interval = TimeSpan.FromMilliseconds(400) };
        _throttle.Tick += (_, _) => { _throttle.Stop(); Scan(); };
        _poll = new DispatcherTimer(DispatcherPriority.Background, Ctx.Dispatcher) { Interval = TimeSpan.FromSeconds(1.5) };
        _poll.Tick += (_, _) => RequestScan();

        if (!Directory.Exists(_folder))
        {
            Log.Info($"Island downloads: folder not found: {_folder}");
            return;
        }
        try
        {
            _watcher = new FileSystemWatcher(_folder)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                InternalBufferSize = 64 * 1024,
            };
            FileSystemEventHandler changed = (_, _) => Ctx.Dispatcher.BeginInvoke(RequestScan);
            _watcher.Created += changed;
            _watcher.Changed += changed;
            _watcher.Deleted += (_, _) => Ctx.Dispatcher.BeginInvoke(() => { _filesVersion++; RequestScan(); });
            _watcher.Renamed += (_, _) => Ctx.Dispatcher.BeginInvoke(RequestScan);
            _watcher.Error += (_, e) => { Log.Error("Island downloads: folder watcher failed", e.GetException()); Ctx.Dispatcher.BeginInvoke(RequestScan); };
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            Log.Error($"Island downloads: can't watch {_folder}", ex);
            _watcher?.Dispose();
            _watcher = null;
        }
        RequestScan();
    }

    protected override void OnStop()
    {
        _generation++;
        _watcher?.Dispose();
        _watcher = null;
        _throttle?.Stop();
        _poll?.Stop();
        _throttle = _poll = null;
        _partials = new(StringComparer.OrdinalIgnoreCase);
        _completed = null;
    }

    /// <summary>Throttled: the first event schedules a scan, the ones in the next 400 ms ride along.</summary>
    private void RequestScan()
    {
        if (!IsRunning || _throttle is null) return;
        if (_scanning) { _rescan = true; return; }
        if (!_throttle.IsEnabled) _throttle.Start();
    }

    private void Scan()
    {
        if (!IsRunning || _scanning) return;
        _scanning = true;
        int gen = _generation;
        var folder = _folder;
        var previous = _partials.ToDictionary(kv => kv.Key, kv => kv.Value with { }, StringComparer.OrdinalIgnoreCase);
        Task.Run(() => DownloadScanner.Scan(folder, previous)).ContinueWith(t =>
        {
            _scanning = false;
            if (gen != _generation) { if (IsRunning) RequestScan(); return; } // restarted mid-scan: scan the new folder
            if (!IsRunning) return;
            if (t.Exception is { } ex) Log.Error("Island downloads: scan failed", ex.GetBaseException());
            else Apply(t.Result);
            if (_rescan) { _rescan = false; RequestScan(); }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void Apply(DownloadScanner.Result result)
    {
        _partials = result.Partials;
        if (result.Completed.Count > 0)
        {
            _filesVersion++;
            if (Settings.ShowCompletedNotice) _completed = (result.Completed[^1], DateTime.UtcNow + CompletedFor);
        }
        if (result.RecentKey != _recentKey) { _recentKey = result.RecentKey; _filesVersion++; }
        if (_poll is not null)
        {
            if (_partials.Count > 0 && !_poll.IsEnabled) _poll.Start();
            else if (_partials.Count == 0 && _poll.IsEnabled) _poll.Stop();
        }
        NotifyUpdated();
    }

    private List<DownloadScanner.Partial> ActivePartials()
    {
        var now = DateTime.UtcNow;
        return _partials.Values.Where(p => p.IsActive(now)).OrderByDescending(p => p.LastGrowth).ToList();
    }

    public IEnumerable<IslandActivity> Activities()
    {
        if (!IsRunning) yield break;
        var active = ActivePartials();
        if (active.Count == 1)
        {
            var p = active[0];
            yield return new IslandActivity("downloads.active", 40, "⬇", $"{DownloadFiles.ShortName(p.DisplayName, 17)} · {DownloadFiles.Size(p.Size)}", OpenSection: "Downloads");
        }
        else if (active.Count > 1)
        {
            yield return new IslandActivity("downloads.active", 40, "⬇", $"{active.Count} downloads · {DownloadFiles.Size(active.Sum(p => p.Size))}", OpenSection: "Downloads");
        }
        if (_completed is { } c)
        {
            if (DateTime.UtcNow < c.Until)
                yield return new IslandActivity("downloads.done", 41, "✓", DownloadFiles.ShortName(c.Name, 26), Accent: IslandStyle.Good, OpenSection: "Downloads");
            else _completed = null;
        }
    }

    // ---------------------------------------------------------------- section

    public FrameworkElement? CreateSection()
    {
        var folder = _folder.Length > 0 ? _folder : Folder;
        var root = new DockPanel { Margin = new Thickness(4, 2, 4, 2), LastChildFill = true };

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var open = IslandStyle.Button("Open folder", () => DownloadFiles.Open(folder), 12);
        open.Margin = new Thickness(0);
        DockPanel.SetDock(open, Dock.Right);
        header.Children.Add(open);
        var title = IslandStyle.Label(Path.GetFileName(folder.TrimEnd('\\')) is { Length: > 0 } n ? n : folder, 12, color: IslandStyle.Muted);
        title.VerticalAlignment = VerticalAlignment.Center;
        title.ToolTip = folder;
        header.Children.Add(title);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var activePanel = new StackPanel();
        DockPanel.SetDock(activePanel, Dock.Top);
        root.Children.Add(activePanel);

        var list = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        root.Children.Add(scroll);

        int loadedVersion = -1, loadToken = 0;
        void Reload()
        {
            loadedVersion = _filesVersion;
            int token = ++loadToken;
            if (list.Children.Count == 0) list.Children.Add(IslandStyle.Label("Loading…", 12, color: IslandStyle.Muted));
            Task.Run(() => DownloadFiles.Recent(folder, 8, TimeSpan.FromDays(3))).ContinueWith(t =>
            {
                if (token != loadToken) return;
                list.Children.Clear();
                if (t.Exception is { } ex)
                {
                    Log.Error("Island downloads: listing failed", ex.GetBaseException());
                    list.Children.Add(IslandStyle.Label("Couldn't read the folder.", 12, color: IslandStyle.Muted));
                    return;
                }
                if (t.Result.Count == 0)
                {
                    list.Children.Add(IslandStyle.Label("Nothing downloaded in the last 3 days.", 12, color: IslandStyle.Muted));
                    return;
                }
                foreach (var f in t.Result) list.Children.Add(FileRow(f, Reload));
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void RefreshActive()
        {
            activePanel.Children.Clear();
            foreach (var p in ActivePartials())
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                var glyph = IslandStyle.Label("⬇", 15, color: IslandStyle.Accent);
                glyph.Width = 28;
                glyph.TextAlignment = TextAlignment.Center;
                row.Children.Add(glyph);
                row.Children.Add(new StackPanel
                {
                    Children =
                    {
                        IslandStyle.Label(p.DisplayName, 13),
                        IslandStyle.Label($"Downloading · {DownloadFiles.Size(p.Size)}", 11, color: IslandStyle.Muted),
                    },
                });
                activePanel.Children.Add(row);
            }
            if (loadedVersion != _filesVersion) Reload();
        }

        return Bind(root, RefreshActive);
    }

    private static FrameworkElement FileRow(DownloadFiles.Entry f, Action reload)
    {
        var icon = new Image { Width = 24, Height = 24, Source = f.Icon, Margin = new Thickness(2, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        var name = IslandStyle.Label(f.Name, 13);
        var detail = IslandStyle.Label($"{DownloadFiles.Size(f.Size)} · {DownloadFiles.Age(f.Time)}", 11, color: IslandStyle.Muted);
        var row = new DockPanel();
        row.Children.Add(icon);
        row.Children.Add(new StackPanel { Children = { name, detail }, VerticalAlignment = VerticalAlignment.Center });
        var border = new Border
        {
            Child = row, Background = Brushes.Transparent, CornerRadius = new CornerRadius(6), Padding = new Thickness(4, 3, 4, 3),
            Cursor = Cursors.Hand, ToolTip = f.Path,
        };
        border.MouseEnter += (_, _) => border.Background = IslandStyle.Card;
        border.MouseLeave += (_, _) => border.Background = Brushes.Transparent;

        Point? down = null;
        border.MouseLeftButtonDown += (_, e) => { down = e.GetPosition(border); border.CaptureMouse(); e.Handled = true; };
        border.MouseLeftButtonUp += (_, e) =>
        {
            border.ReleaseMouseCapture();
            if (down is null) return;
            down = null;
            e.Handled = true;
            DownloadFiles.Open(f.Path);
        };
        border.MouseMove += (_, e) =>
        {
            if (down is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var d = e.GetPosition(border) - start;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            down = null;
            border.ReleaseMouseCapture();
            if (!File.Exists(f.Path)) return;
            try
            {
                var data = new DataObject(DataFormats.FileDrop, new[] { f.Path });
                DragDrop.DoDragDrop(border, data, DragDropEffects.Copy | DragDropEffects.Link);
            }
            catch (Exception ex) { Log.Error("Island downloads: drag failed", ex); }
        };

        var menu = new ContextMenu();
        menu.Items.Add(MenuItem("Open", () => DownloadFiles.Open(f.Path)));
        menu.Items.Add(MenuItem("Show in folder", () => DownloadFiles.ShowInFolder(f.Path)));
        menu.Items.Add(MenuItem("Copy", () => DownloadFiles.CopyToClipboard(f.Path)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem("Delete", () => { if (DownloadFiles.Recycle(f.Path)) reload(); }));
        border.ContextMenu = menu;
        return border;
    }

    private static MenuItem MenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) =>
        {
            try { action(); }
            catch (Exception ex) { Log.Error($"Island downloads: {header} failed", ex); Osd.Show($"{header} failed: {ex.Message}"); }
        };
        return item;
    }

    // ---------------------------------------------------------------- settings

    public override FrameworkElement? CreateSettings()
    {
        var folderText = Ui.Muted(Folder);
        var change = Ui.Button("Change…", () =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Watch downloads in", InitialDirectory = Directory.Exists(Folder) ? Folder : "" };
            if (dlg.ShowDialog() != true) return;
            Settings.Folder = dlg.FolderName;
            folderText.Text = Folder;
            SaveAndRestart();
        });
        var reset = Ui.Button("Default", () => { Settings.Folder = ""; folderText.Text = Folder; SaveAndRestart(); });
        return Ui.Stack(
            Ui.Card(Ui.Stack(
                Ui.Row("Folder", Ui.Horizontal(change, reset), "Files that land here show up in the island."),
                folderText), "Downloads folder"),
            Ui.Card(Ui.Stack(
                Ui.Toggle("Show \"✓ file name\" in the island when a download finishes", Settings.ShowCompletedNotice,
                    v => { Settings.ShowCompletedNotice = v; SaveSettings(); }),
                Ui.Muted("Downloads in progress (.crdownload, .part, .partial, .opdownload…) always show with their size."))));
    }
}
