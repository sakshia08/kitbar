// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kitbar.App.Features.Capture;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Kitbar.App.UI;

namespace Kitbar.App.Features.Island.Watch;

public enum WatchMode { Change, Text }

public enum WatchSensitivity { Low, Medium, High }

public sealed class IslandWatchSettings
{
    /// <summary>Seconds between captures: 1, 2, 5 or 10.</summary>
    public int IntervalSeconds { get; set; } = 2;
    public WatchMode DefaultMode { get; set; } = WatchMode.Change;
    public WatchSensitivity Sensitivity { get; set; } = WatchSensitivity.Medium;
    /// <summary>Text to look for in "When text appears" mode (each watch can change its own).</summary>
    public string DefaultKeyword { get; set; } = "";
}

/// <summary>Turn part of any window into a live activity with alerts.</summary>
public sealed class IslandWatchModule(FeatureContext ctx)
    : FeatureModule<IslandWatchSettings>(ctx, "islandWatch"), IIslandExtension, ICommandProvider
{
    private const int MaxWatches = 3;
    private static readonly TimeSpan OcrEvery = TimeSpan.FromSeconds(5);

    private readonly List<WatchItem> _watches = new();
    private int _nextNumber = 1, _generation;
    private bool _selecting;

    private sealed class WatchItem
    {
        public required int Number;
        public required IntPtr Hwnd;
        public required Int32Rect Area;
        public required CancellationTokenSource Cts;
        public string Title = "";
        public volatile WatchMode Mode;
        public volatile string Keyword = "";
        public double Scale = 1;
        public bool ScreenOnly;
        // UI thread only
        public BitmapSource? Thumb;
        public bool Alerted, Ended;
        public string? AlertText, Status;
        public string Key => $"watch.{Number}";
    }

    public string? SectionTitle => "Watch";
    public int SectionOrder => 70;

    private double Threshold => Settings.Sensitivity switch
    {
        WatchSensitivity.High => 0.3,
        WatchSensitivity.Low => 3.0,
        _ => 1.0,
    };

    private TimeSpan Interval => TimeSpan.FromSeconds(Settings.IntervalSeconds is 1 or 2 or 5 or 10 ? Settings.IntervalSeconds : 2);

    protected override void OnStart() => _generation++;

    protected override void OnStop()
    {
        _generation++;
        foreach (var w in _watches) w.Cts.Cancel();
        _watches.Clear();
        _selecting = false;
    }

    public IEnumerable<CommandItem> Commands()
    {
        if (!IsRunning) yield break;
        yield return new CommandItem("Watch an area…", "Island · turn part of any window into a live activity with alerts",
            _ => AddAsync().ContinueWith(_ => { }, TaskScheduler.Default), Id: "islandWatch.add");
    }

    // ---------------------------------------------------------------- adding

    public async Task AddAsync()
    {
        if (!IsRunning || _selecting) return;
        if (_watches.Count(w => !w.Ended) >= MaxWatches) { Osd.Show($"👁 Already watching {MaxWatches} areas: stop one first", 2.5); return; }
        _selecting = true;
        int gen = _generation;
        try
        {
            await Task.Delay(150); // let the Command Bar / island get out of the way
            var sel = await RegionSelector.SelectAsync(SelectMode.Area, "Drag over the part of a window to watch · Esc: cancel");
            if (sel is null || gen != _generation || !IsRunning) return;
            if (sel.Width < 4 || sel.Height < 4) return;

            var hwnd = WindowInfo.RootAt(sel.X + sel.Width / 2, sel.Y + sel.Height / 2);
            Native.GetWindowThreadProcessId(hwnd, out var pid);
            if (hwnd == IntPtr.Zero || pid == (uint)Environment.ProcessId || WindowInfo.IsShellWindow(hwnd) || !Native.GetWindowRect(hwnd, out var wr))
            {
                Osd.Show("👁 Pick an area inside an app window", 2.5);
                return;
            }
            int x = Math.Max(sel.X, wr.Left), y = Math.Max(sel.Y, wr.Top);
            int r = Math.Min(sel.X + sel.Width, wr.Right), b = Math.Min(sel.Y + sel.Height, wr.Bottom);
            if (r - x < 4 || b - y < 4) { Osd.Show("👁 Pick an area inside an app window", 2.5); return; }
            var area = new Int32Rect(x - wr.Left, y - wr.Top, r - x, b - y);

            // Work out how this window renders off-screen by comparing with what's on screen right now.
            var reference = sel.Image;
            var (scale, screenOnly) = await Task.Run(() => Calibrate(hwnd, area, reference));
            if (gen != _generation || !IsRunning) return;

            // Make room: ended watches go first.
            while (_watches.Count >= MaxWatches && _watches.FirstOrDefault(w => w.Ended) is { } ended) _watches.Remove(ended);
            if (_watches.Count >= MaxWatches) { Osd.Show($"👁 Already watching {MaxWatches} areas: stop one first", 2.5); return; }

            var item = new WatchItem
            {
                Number = _nextNumber++, Hwnd = hwnd, Area = area, Cts = new CancellationTokenSource(),
                Title = WindowInfo.Title(hwnd) is { Length: > 0 } t ? t : WindowInfo.ProcessNameOf(hwnd) ?? "Window",
                Mode = Settings.DefaultMode, Keyword = Settings.DefaultKeyword.Trim(), Scale = scale, ScreenOnly = screenOnly,
                Thumb = reference,
            };
            _watches.Add(item);
            StartLoop(item, gen);
            NotifyUpdated();
            Osd.Show($"👁 Watching {Short(item.Title, 40)}");
        }
        catch (Exception ex) { Log.Error("Island watch: adding an area failed", ex); Osd.Show($"Watch: {ex.Message}"); }
        finally { _selecting = false; }
    }

    /// <summary>Chooses between PrintWindow at 1:1, PrintWindow at the DPI-virtualization scale, or plain screen copies.</summary>
    private static (double Scale, bool ScreenOnly) Calibrate(IntPtr hwnd, Int32Rect area, BitmapSource? reference)
    {
        try
        {
            double virt = WindowGrabber.VirtualizationScale(hwnd);
            var candidates = Math.Abs(virt - 1) < 0.01 ? new[] { 1.0 } : new[] { 1.0, 1 / virt };
            if (reference is null) return (candidates[^1], false);
            var (rp, rw, rh) = WindowGrabber.Bgra(reference);
            var target = WindowGrabber.Signature(rp, rw, rh);
            double best = double.MaxValue, bestScale = 1;
            foreach (var s in candidates)
            {
                var (status, frame) = WindowGrabber.Grab(hwnd, area, s, screenOnly: false);
                if (status != GrabStatus.Ok || frame is null) continue;
                var d = WindowGrabber.SignatureDistance(target, WindowGrabber.Signature(frame.Pixels, frame.Width, frame.Height));
                if (d < best) { best = d; bestScale = s; }
            }
            // Nothing off-screen looks like what's on screen (GPU surfaces, protected content): copy the screen instead.
            return best > 25 ? (1, true) : (bestScale, false);
        }
        catch (Exception ex)
        {
            Log.Error("Island watch: calibration failed", ex);
            return (1, true);
        }
    }

    // ---------------------------------------------------------------- watching

    private void StartLoop(WatchItem w, int gen)
    {
        var token = w.Cts.Token;
        _ = Task.Run(async () =>
        {
            var detector = new ChangeDetector();
            var lastOcr = DateTime.MinValue;
            bool? textWasThere = null;
            string ocrKeyword = "";
            WatchMode lastMode = w.Mode;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var (status, frame) = WindowGrabber.Grab(w.Hwnd, w.Area, w.Scale, w.ScreenOnly);
                    var title = status == GrabStatus.Gone ? null : WindowInfo.Title(w.Hwnd);
                    bool changed = false, textHit = false;
                    string? problem = status switch
                    {
                        GrabStatus.Minimized => "Window minimized",
                        GrabStatus.Failed => "Can't capture the window",
                        _ => null,
                    };
                    var mode = w.Mode;
                    if (mode != lastMode) { detector.Reset(); textWasThere = null; lastMode = mode; }
                    if (frame is not null)
                    {
                        if (mode == WatchMode.Change) changed = detector.Push(frame, Threshold);
                        else
                        {
                            var keyword = w.Keyword;
                            if (keyword != ocrKeyword) { ocrKeyword = keyword; textWasThere = null; lastOcr = DateTime.MinValue; }
                            if (keyword.Length == 0) problem = "Type the text to look for";
                            else if (DateTime.UtcNow - lastOcr >= OcrEvery)
                            {
                                lastOcr = DateTime.UtcNow;
                                var ocr = await TextRecognizer.RecognizeAsync(frame.Image, keepLineBreaks: false).ConfigureAwait(false);
                                if (ocr.Text is null && ocr.Problem is { } p && p.StartsWith("No text-recognition", StringComparison.Ordinal)) problem = p;
                                else
                                {
                                    bool there = ocr.Text?.Contains(keyword, StringComparison.CurrentCultureIgnoreCase) == true;
                                    textHit = there && textWasThere == false;
                                    textWasThere = there;
                                }
                            }
                        }
                    }
                    var post = (status, frame?.Image, title, changed, textHit, problem);
                    _ = Ctx.Dispatcher.BeginInvoke(() => Apply(w, gen, post.status, post.Image, post.title, post.changed, post.textHit, post.problem));
                    if (status == GrabStatus.Gone) return;
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { Log.Error("Island watch: capture failed", ex); }
                try { await Task.Delay(Interval, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }, token).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    private void Apply(WatchItem w, int gen, GrabStatus status, BitmapSource? image, string? title, bool changed, bool textHit, string? problem)
    {
        if (gen != _generation || !IsRunning || !_watches.Contains(w) || w.Ended) return;
        if (status == GrabStatus.Gone)
        {
            w.Ended = true;
            w.Status = "Ended: the window was closed";
            w.Cts.Cancel();
            NotifyUpdated();
            return;
        }
        if (image is not null) w.Thumb = image;
        if (!string.IsNullOrEmpty(title)) w.Title = title;
        w.Status = problem;
        if ((changed || textHit) && !w.Alerted)
        {
            w.Alerted = true;
            if (textHit)
            {
                w.AlertText = $"“{Short(w.Keyword, 16)}” appeared";
                Ctx.Tray.Notify("Watch", $"“{w.Keyword}” appeared in {w.Title}");
            }
            else
            {
                w.AlertText = $"Changed: {Short(w.Title, 18)}";
                Ctx.Tray.Notify("Watch", $"{w.Title} changed");
            }
        }
        NotifyUpdated();
    }

    private void Remove(WatchItem w)
    {
        w.Cts.Cancel();
        _watches.Remove(w);
        NotifyUpdated();
    }

    public IEnumerable<IslandActivity> Activities()
    {
        if (!IsRunning) yield break;
        foreach (var w in _watches)
        {
            if (w.Ended) continue;
            if (w.Alerted)
                yield return new IslandActivity(w.Key, 95, "👁", w.AlertText ?? "Changed", Accent: IslandStyle.Warn, Alert: true, OpenSection: "Watch");
            else
                yield return new IslandActivity(w.Key, 15, "👁", Short(w.Title, 26), OpenSection: "Watch");
        }
    }

    // ---------------------------------------------------------------- section

    public FrameworkElement? CreateSection()
    {
        // Opening the section is how alerts are acknowledged.
        foreach (var w in _watches) { w.Alerted = false; w.AlertText = null; }

        var cards = new WrapPanel { Orientation = Orientation.Horizontal };
        var add = IslandStyle.Button("Watch an area…", () => _ = AddAsync(), 12);
        var hint = IslandStyle.Label("Turn part of any window into a live activity with alerts.", 12, color: IslandStyle.Muted);
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.Margin = new Thickness(4, 0, 0, 6);
        var header = new DockPanel { Children = { add, hint } };
        DockPanel.SetDock(add, Dock.Left);
        DockPanel.SetDock(header, Dock.Top);
        var root = new DockPanel { Margin = new Thickness(4, 2, 4, 2), Children = { header, cards } };

        string shape = "";
        var parts = new Dictionary<WatchItem, CardParts>();
        void Refresh()
        {
            var nowShape = string.Join("|", _watches.Select(w => $"{w.Number}:{w.Ended}:{w.Mode}"));
            if (nowShape != shape)
            {
                shape = nowShape;
                cards.Children.Clear();
                parts.Clear();
                foreach (var w in _watches)
                {
                    var p = BuildCard(w);
                    parts[w] = p;
                    cards.Children.Add(p.Root);
                }
                if (_watches.Count == 0)
                {
                    var empty = IslandStyle.Label("Drag over a progress bar, a build log or a chat and the island tells you when it changes.", 12, color: IslandStyle.Muted);
                    empty.TextWrapping = TextWrapping.Wrap;
                    empty.Margin = new Thickness(0, 8, 0, 0);
                    cards.Children.Add(empty);
                }
            }
            foreach (var (w, p) in parts) Update(w, p);
            add.IsEnabled = _watches.Count(w => !w.Ended) < MaxWatches;
        }
        return Bind(root, Refresh);
    }

    private sealed record CardParts(Border Root, Image Thumb, TextBlock Title, TextBlock Status);

    private CardParts BuildCard(WatchItem w)
    {
        var thumb = new Image { MaxWidth = 150, MaxHeight = 90, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
        RenderOptions.SetBitmapScalingMode(thumb, BitmapScalingMode.HighQuality);
        var thumbBox = new Border { Height = 90, Width = 150, Background = IslandStyle.Background, CornerRadius = new CornerRadius(4), Child = thumb };
        var title = IslandStyle.Label("", 12, bold: true);
        title.Margin = new Thickness(0, 4, 0, 0);
        var status = IslandStyle.Label("", 11, color: IslandStyle.Muted);

        var stack = new StackPanel { Width = 150, Children = { thumbBox, title } };
        if (!w.Ended)
        {
            var mode = IslandStyle.Button(w.Mode == WatchMode.Change ? "When it changes ▾" : "When text appears ▾", () =>
            {
                w.Mode = w.Mode == WatchMode.Change ? WatchMode.Text : WatchMode.Change;
                w.Alerted = false;
                NotifyUpdated();
            }, 11);
            mode.Padding = new Thickness(6, 2, 6, 3);
            mode.Margin = new Thickness(0, 2, 0, 2);
            mode.HorizontalAlignment = HorizontalAlignment.Left;
            mode.ToolTip = "Switch between alerting on any change and on a word appearing";
            stack.Children.Add(mode);
            if (w.Mode == WatchMode.Text)
            {
                var box = new TextBox
                {
                    Text = w.Keyword, FontSize = 12, Foreground = IslandStyle.Text, Background = IslandStyle.Background, CaretBrush = IslandStyle.Text,
                    BorderBrush = IslandStyle.Muted, BorderThickness = new Thickness(1), Padding = new Thickness(3, 1, 3, 1), Margin = new Thickness(0, 0, 0, 2),
                    ToolTip = "Alert when this text shows up in the area (checked every 5 s)",
                };
                box.TextChanged += (_, _) => w.Keyword = box.Text.Trim();
                stack.Children.Add(box);
            }
        }
        stack.Children.Add(status);
        var stop = IslandStyle.Button(w.Ended ? "Remove" : "Stop", () => Remove(w), 11);
        stop.Padding = new Thickness(8, 2, 8, 3);
        stop.Margin = new Thickness(0, 4, 0, 0);
        stop.HorizontalAlignment = HorizontalAlignment.Left;
        stop.Background = IslandStyle.Background;
        stack.Children.Add(stop);

        var root = new Border
        {
            Child = stack, Background = IslandStyle.Card, CornerRadius = new CornerRadius(8), Padding = new Thickness(6),
            Margin = new Thickness(0, 0, 6, 6), BorderThickness = new Thickness(1.5), BorderBrush = Brushes.Transparent,
            Opacity = w.Ended ? 0.6 : 1,
        };
        return new CardParts(root, thumb, title, status);
    }

    private static void Update(WatchItem w, CardParts p)
    {
        if (!ReferenceEquals(p.Thumb.Source, w.Thumb)) p.Thumb.Source = w.Thumb;
        p.Title.Text = w.Title;
        p.Title.ToolTip = w.Title;
        string status = w.Status ?? (w.Mode == WatchMode.Change ? "Alerts when it changes" : "Alerts when the text appears");
        if (w.Alerted && w.AlertText is { } a) status = a;
        p.Status.Text = status;
        p.Status.Foreground = w.Alerted ? IslandStyle.Warn : w.Ended || w.Status is not null ? IslandStyle.Muted : IslandStyle.Good;
        p.Root.BorderBrush = w.Alerted ? IslandStyle.Warn : Brushes.Transparent;
    }

    private static string Short(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    // ---------------------------------------------------------------- settings

    public override FrameworkElement? CreateSettings()
    {
        var keyword = new TextBox { Text = Settings.DefaultKeyword, MinWidth = 160 };
        keyword.LostFocus += (_, _) => { Settings.DefaultKeyword = keyword.Text.Trim(); SaveSettings(); };
        return Ui.Stack(
            Ui.Card(Ui.Stack(
                Ui.Row("Check every", Ui.Combo([1, 2, 5, 10], Settings.IntervalSeconds, s => s == 1 ? "1 second" : $"{s} seconds",
                    s => { Settings.IntervalSeconds = s; SaveSettings(); }), "Text is read at most every 5 seconds."),
                Ui.Row("New watches alert", Ui.Combo([WatchMode.Change, WatchMode.Text], Settings.DefaultMode,
                    m => m == WatchMode.Change ? "When it changes" : "When text appears", m => { Settings.DefaultMode = m; SaveSettings(); })),
                Ui.Row("Text to look for", keyword, "Used by new watches in \"When text appears\" mode; each watch can change it in the island."),
                Ui.Row("Change sensitivity", Ui.Combo([WatchSensitivity.Low, WatchSensitivity.Medium, WatchSensitivity.High], Settings.Sensitivity,
                    s => s switch { WatchSensitivity.Low => "Low (big changes only)", WatchSensitivity.High => "High (any small change)", _ => "Medium" },
                    s => { Settings.Sensitivity = s; SaveSettings(); }), "Blinking cursors and spinners are ignored."))),
            Ui.Card(Ui.Stack(
                Ui.Label("Use \"Watch an area…\" in the island or the Command Bar, then drag over part of any window. " +
                         "It keeps watching while the window is covered, up to 3 areas at a time."),
                Ui.Muted("Watches last until you stop them, the window closes or Kitbar quits."))));
    }
}
