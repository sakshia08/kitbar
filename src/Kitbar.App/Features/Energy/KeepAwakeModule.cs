// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.UI;

namespace Kitbar.App.Features.Energy;

public sealed class KeepAwakeSettings
{
    public bool KeepDisplayOn { get; set; } = true;
    public int LastMinutes { get; set; } = 0; // 0 = until turned off
    public string Shortcut { get; set; } = "Ctrl+Alt+A";
}

public sealed class KeepAwakeModule(FeatureContext ctx) : FeatureModule<KeepAwakeSettings>(ctx, "keepAwake"), ICommandProvider
{
    private static readonly int[] Durations = [0, 15, 30, 60, 120, 240, 480];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(15) };
    private DateTime? _until;
    private bool _active;

    protected override void OnStart()
    {
        _timer.Tick += OnTick;
        Hotkey(Settings.Shortcut, () => SetActive(!_active, Settings.LastMinutes));
    }

    protected override void OnStop()
    {
        _timer.Tick -= OnTick;
        SetActive(false, 0);
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_until is { } u && DateTime.Now >= u) SetActive(false, 0);
        else NotifyUpdated();
    }

    private void SetActive(bool on, int minutes)
    {
        _active = on;
        _until = on && minutes > 0 ? DateTime.Now.AddMinutes(minutes) : null;
        var flags = Native.ExecutionState.Continuous;
        if (on)
        {
            flags |= Native.ExecutionState.SystemRequired;
            if (Settings.KeepDisplayOn) flags |= Native.ExecutionState.DisplayRequired;
        }
        Native.SetThreadExecutionState(flags);
        if (on) _timer.Start(); else _timer.Stop();
        Ctx.Tray.SetBadge(Id, on, System.Drawing.Color.FromArgb(255, 196, 0), "Keeping awake", priority: 1);
        NotifyUpdated();
    }

    private string Status() => !_active ? "Off — your PC sleeps normally"
        : _until is { } u ? $"On until {u:HH:mm} ({Math.Max(1, (int)Math.Ceiling((u - DateTime.Now).TotalMinutes))} min left)"
        : "On until you turn it off";

    private static string DurationLabel(int m) => m == 0 ? "Until I turn it off" : m < 60 ? $"{m} minutes" : $"{m / 60} hour{(m >= 120 ? "s" : "")}";

    public IEnumerable<CommandItem> Commands()
    {
        yield return _active
            ? new CommandItem("Keep awake: turn off", Status(), _ => SetActive(false, 0), Id: "keepAwake.toggle")
            : new CommandItem("Keep awake: turn on", DurationLabel(Settings.LastMinutes), _ => SetActive(true, Settings.LastMinutes), Id: "keepAwake.toggle");
    }

    public override FrameworkElement CreateTile()
    {
        var status = Ui.Muted(Status());
        var toggle = new CheckBox { Content = "Keep awake", IsChecked = _active };
        var duration = Ui.Combo(Durations, Settings.LastMinutes, DurationLabel, m =>
        {
            Settings.LastMinutes = m;
            SaveSettings();
            if (_active) SetActive(true, m);
        });
        toggle.Checked += (_, _) => { if (!_active) SetActive(true, Settings.LastMinutes); };
        toggle.Unchecked += (_, _) => { if (_active) SetActive(false, 0); };
        var row = new DockPanel();
        DockPanel.SetDock(duration, Dock.Right);
        row.Children.Add(duration);
        row.Children.Add(toggle);
        return Bind(Ui.Stack(row, status), () => { toggle.IsChecked = _active; status.Text = Status(); });
    }

    public override FrameworkElement CreateSettings()
    {
        var hk = new HotkeyBox(Settings.Shortcut);
        hk.HotkeyChanged += s => { Settings.Shortcut = s; SaveAndRestartKeepingState(); };
        return Ui.Card(Ui.Stack(
            Ui.Toggle("Keep the screen on too", Settings.KeepDisplayOn, v => { Settings.KeepDisplayOn = v; SaveSettings(); if (_active) SetActive(true, Settings.LastMinutes); }),
            Ui.Row("Toggle shortcut", hk, "Uses the duration chosen in the panel")));
    }

    private void SaveAndRestartKeepingState()
    {
        bool was = _active;
        var until = _until;
        SaveAndRestart();
        if (was) { SetActive(true, 0); _until = until; }
    }
}
