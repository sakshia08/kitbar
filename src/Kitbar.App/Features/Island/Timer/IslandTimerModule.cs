// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Kitbar.App.Hosting;
using Kitbar.App.UI;

namespace Kitbar.App.Features.Island.Timer;

public sealed class IslandTimerSettings
{
    public int FocusMinutes { get; set; } = 25;
    public int BreakMinutes { get; set; } = 5;
    public bool PlaySound { get; set; } = true;
}

/// <summary>Countdown timers, a stopwatch and focus sessions (work / break), shown live in the island.</summary>
public sealed class IslandTimerModule(FeatureContext ctx) : FeatureModule<IslandTimerSettings>(ctx, "islandTimer"), IIslandExtension, ICommandProvider
{
    private sealed class Countdown
    {
        public int Id;
        public string Label = "";
        public TimeSpan Length;
        public DateTime End;
        public TimeSpan? PausedLeft;
        public TimeSpan Left => PausedLeft ?? (End - DateTime.UtcNow > TimeSpan.Zero ? End - DateTime.UtcNow : TimeSpan.Zero);
    }

    private readonly List<Countdown> _timers = new();
    private readonly Stopwatch _stopwatch = new();
    private readonly List<TimeSpan> _laps = new();
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private (string Text, DateTime Until)? _done;
    private int _nextId = 1;
    // focus session
    private bool _focusActive, _onBreak;
    private DateTime _focusEnd;
    private int _focusRounds;

    protected override void OnStart()
    {
        _tick.Tick += OnTick;
        _tick.Start();
        Track(() => { _tick.Stop(); _tick.Tick -= OnTick; });
    }

    private void OnTick(object? s, EventArgs e)
    {
        foreach (var t in _timers.Where(t => t.PausedLeft is null && t.Left <= TimeSpan.Zero).ToList())
        {
            _timers.Remove(t);
            Finish($"⏰ {(t.Label.Length > 0 ? t.Label : Format(t.Length) + " timer")} done");
        }
        if (_focusActive && DateTime.UtcNow >= _focusEnd)
        {
            if (_onBreak) { _onBreak = false; _focusEnd = DateTime.UtcNow.AddMinutes(Settings.FocusMinutes); Finish("🎯 Break over — focus"); }
            else { _focusRounds++; _onBreak = true; _focusEnd = DateTime.UtcNow.AddMinutes(Settings.BreakMinutes); Finish($"☕ Focus #{_focusRounds} done — take a break"); }
        }
        NotifyUpdated();
    }

    private void Finish(string text)
    {
        _done = (text, DateTime.UtcNow.AddSeconds(30));
        if (Settings.PlaySound) SystemSounds.Exclamation.Play();
        Ctx.Tray.Notify("Timer", text);
    }

    public void StartTimer(TimeSpan length, string label = "")
    {
        if (length <= TimeSpan.Zero) return;
        _timers.Add(new Countdown { Id = _nextId++, Label = label, Length = length, End = DateTime.UtcNow + length });
        NotifyUpdated();
    }

    public void StartFocus()
    {
        _focusActive = true;
        _onBreak = false;
        _focusRounds = 0;
        _focusEnd = DateTime.UtcNow.AddMinutes(Settings.FocusMinutes);
        NotifyUpdated();
    }

    private static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";

    // ---- island

    public string? SectionTitle => "Timer";
    public int SectionOrder => 20;

    public IEnumerable<IslandActivity> Activities()
    {
        if (_done is { } d && DateTime.UtcNow < d.Until) yield return new IslandActivity("timer.done", 100, "⏰", d.Text[2..].Trim(), IslandStyle.Warn, Alert: true, OpenSection: "Timer");
        if (_timers.OrderBy(t => t.Left).FirstOrDefault() is { } next)
            yield return new IslandActivity($"timer.{next.Id}", 80, next.PausedLeft is null ? "⏱" : "⏸",
                Format(next.Left) + (next.Label.Length > 0 ? " · " + next.Label : "") + (_timers.Count > 1 ? $"  (+{_timers.Count - 1})" : ""),
                IslandStyle.Accent, 1 - next.Left / next.Length, OpenSection: "Timer");
        if (_focusActive)
        {
            var left = _focusEnd - DateTime.UtcNow;
            var total = TimeSpan.FromMinutes(_onBreak ? Settings.BreakMinutes : Settings.FocusMinutes);
            yield return new IslandActivity("timer.focus", 78, _onBreak ? "☕" : "🎯", (_onBreak ? "Break " : "Focus ") + Format(left < TimeSpan.Zero ? TimeSpan.Zero : left),
                _onBreak ? IslandStyle.Good : IslandStyle.Accent, 1 - left / total, OpenSection: "Timer");
        }
        if (_stopwatch.IsRunning)
            yield return new IslandActivity("timer.stopwatch", 75, "⏱", Format(_stopwatch.Elapsed) + $".{_stopwatch.Elapsed.Milliseconds / 100}", OpenSection: "Timer");
    }

    public FrameworkElement CreateSection()
    {
        var root = new StackPanel();
        var presets = new WrapPanel();
        foreach (var m in new[] { 1, 3, 5, 10, 15, 25, 45, 60 })
            presets.Children.Add(IslandStyle.Button(m < 60 ? $"{m} min" : "1 h", () => StartTimer(TimeSpan.FromMinutes(m))));
        var custom = new TextBox { Width = 48, Text = "20", VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 6) };
        var label = new TextBox { Width = 120, Text = "", ToolTip = "Label (optional)", Margin = new Thickness(0, 0, 6, 6) };
        presets.Children.Add(custom);
        presets.Children.Add(label);
        presets.Children.Add(IslandStyle.Button("Start", () =>
        {
            if (double.TryParse(custom.Text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var min))
                StartTimer(TimeSpan.FromMinutes(min), label.Text.Trim());
        }));
        root.Children.Add(presets);

        var running = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
        var stopwatchText = IslandStyle.Label("", 20, bold: true);
        var stopwatchButtons = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        var focusText = IslandStyle.Label("", 13);
        var focusButtons = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };

        // Rebuild buttons only when something structural changes; otherwise just update the numbers,
        // so a click never lands on a button that was replaced mid-press.
        string shape = "";
        var updaters = new List<Action>();
        void Refresh()
        {
            var sig = string.Join(",", _timers.Select(t => $"{t.Id}{(t.PausedLeft is null ? "r" : "p")}")) +
                      $"|{(_done is { } dd && DateTime.UtcNow < dd.Until)}|{_stopwatch.IsRunning}|{_stopwatch.Elapsed > TimeSpan.Zero}|{_focusActive}";
            if (sig != shape)
            {
                shape = sig;
                Rebuild();
            }
            foreach (var u in updaters) u();
        }

        void Rebuild()
        {
            updaters.Clear();
            running.Children.Clear();
            if (_done is { } d && DateTime.UtcNow < d.Until)
                running.Children.Add(new WrapPanel { Children = { IslandStyle.Label(d.Text, 14, true, IslandStyle.Warn), IslandStyle.Button("Dismiss", () => { _done = null; NotifyUpdated(); }) } });
            foreach (var t in _timers.OrderBy(t => t.Left))
            {
                var timer = t;
                var row = new WrapPanel();
                var text = IslandStyle.Label("", 15, bold: true);
                text.Width = 170;
                updaters.Add(() => text.Text = $"{Format(timer.Left)}  {timer.Label}");
                row.Children.Add(text);
                row.Children.Add(IslandStyle.Button(t.PausedLeft is null ? "Pause" : "Resume", () =>
                {
                    if (timer.PausedLeft is { } left) { timer.End = DateTime.UtcNow + left; timer.PausedLeft = null; }
                    else timer.PausedLeft = timer.Left;
                    NotifyUpdated();
                }, 12));
                row.Children.Add(IslandStyle.Button("+1 min", () => { if (timer.PausedLeft is { } l) timer.PausedLeft = l + TimeSpan.FromMinutes(1); else timer.End += TimeSpan.FromMinutes(1); timer.Length += TimeSpan.FromMinutes(1); NotifyUpdated(); }, 12));
                row.Children.Add(IslandStyle.Button("Cancel", () => { _timers.Remove(timer); NotifyUpdated(); }, 12));
                running.Children.Add(row);
            }
            updaters.Add(() => stopwatchText.Text = $"⏱ {Format(_stopwatch.Elapsed)}.{_stopwatch.Elapsed.Milliseconds / 100}" + (_laps.Count > 0 ? $"   laps: {string.Join(", ", _laps.TakeLast(3).Select(Format))}" : ""));
            stopwatchButtons.Children.Clear();
            stopwatchButtons.Children.Add(IslandStyle.Button(_stopwatch.IsRunning ? "Stop" : "Start stopwatch", () => { if (_stopwatch.IsRunning) _stopwatch.Stop(); else _stopwatch.Start(); NotifyUpdated(); }, 12));
            if (_stopwatch.IsRunning) stopwatchButtons.Children.Add(IslandStyle.Button("Lap", () => { _laps.Add(_stopwatch.Elapsed); NotifyUpdated(); }, 12));
            if (_stopwatch.Elapsed > TimeSpan.Zero) stopwatchButtons.Children.Add(IslandStyle.Button("Reset", () => { _stopwatch.Reset(); _laps.Clear(); NotifyUpdated(); }, 12));
            updaters.Add(() => focusText.Text = _focusActive
                ? $"{(_onBreak ? "☕ Break" : "🎯 Focus")} · {Format(_focusEnd - DateTime.UtcNow > TimeSpan.Zero ? _focusEnd - DateTime.UtcNow : TimeSpan.Zero)} left · {_focusRounds} done"
                : $"Focus sessions: {Settings.FocusMinutes} min work, {Settings.BreakMinutes} min break");
            focusButtons.Children.Clear();
            if (_focusActive)
            {
                focusButtons.Children.Add(IslandStyle.Button("Skip", () => { _focusEnd = DateTime.UtcNow; }, 12));
                focusButtons.Children.Add(IslandStyle.Button("Stop", () => { _focusActive = false; NotifyUpdated(); }, 12));
            }
            else focusButtons.Children.Add(IslandStyle.Button("Start focus", StartFocus, 12));
        }

        root.Children.Add(running);
        var bottom = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        bottom.ColumnDefinitions.Add(new ColumnDefinition());
        bottom.ColumnDefinitions.Add(new ColumnDefinition());
        var sw = new StackPanel { Children = { stopwatchText, stopwatchButtons } };
        var focus = new StackPanel { Children = { focusText, focusButtons } };
        Grid.SetColumn(focus, 1);
        bottom.Children.Add(sw);
        bottom.Children.Add(focus);
        root.Children.Add(bottom);
        return Bind(new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Refresh);
    }

    // ---- elsewhere

    public IEnumerable<CommandItem> Commands() =>
    [
        new("Timer: 5 minutes", "Dynamic Island", _ => StartTimer(TimeSpan.FromMinutes(5)), Id: "islandTimer.5"),
        new("Timer: 25 minutes", "Dynamic Island", _ => StartTimer(TimeSpan.FromMinutes(25)), Id: "islandTimer.25"),
        new("Start focus session", $"{Settings.FocusMinutes} min focus, {Settings.BreakMinutes} min break", _ => StartFocus(), Id: "islandTimer.focus"),
        new("Start / stop stopwatch", "Dynamic Island", _ => { if (_stopwatch.IsRunning) _stopwatch.Stop(); else _stopwatch.Start(); }, Id: "islandTimer.stopwatch"),
    ];

    public override FrameworkElement CreateTile() => Ui.Wrap(
        Ui.Button("5 min", () => StartTimer(TimeSpan.FromMinutes(5))),
        Ui.Button("25 min", () => StartTimer(TimeSpan.FromMinutes(25))),
        Ui.Button("Focus session", StartFocus));

    public override FrameworkElement CreateSettings() => Ui.Card(Ui.Stack(
        Ui.Row("Focus length", Ui.Combo([15, 25, 45, 50, 90], Settings.FocusMinutes, m => $"{m} min", m => { Settings.FocusMinutes = m; SaveSettings(); })),
        Ui.Row("Break length", Ui.Combo([3, 5, 10, 15], Settings.BreakMinutes, m => $"{m} min", m => { Settings.BreakMinutes = m; SaveSettings(); })),
        Ui.Toggle("Play a sound when a timer ends", Settings.PlaySound, v => { Settings.PlaySound = v; SaveSettings(); })));
}
