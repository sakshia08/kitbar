// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Windows.Devices.Enumeration;

namespace Kitbar.App.Features.Island.Accessories;

public sealed class IslandAccessoriesSettings
{
    /// <summary>Warn when a connected device drops to this percent or lower (10, 20 or 30).</summary>
    public int LowThreshold { get; set; } = 20;
    /// <summary>Show "🎧 Name · 80%" briefly when a device connects.</summary>
    public bool ShowConnected { get; set; } = true;
}

/// <summary>Bluetooth accessory battery levels in the island, with a low-battery warning and a "connected" notice.</summary>
public sealed class IslandAccessoriesModule(FeatureContext ctx)
    : FeatureModule<IslandAccessoriesSettings>(ctx, "islandAccessories"), IIslandExtension
{
    private static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan LowFor = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ConnectedFor = TimeSpan.FromSeconds(6);

    private CancellationTokenSource? _cts;
    private DeviceWatcher? _watcher;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _generation;

    // UI-thread state
    private List<Accessory> _devices = [];
    private readonly Dictionary<string, bool> _wasConnected = new();
    private readonly HashSet<string> _warned = new();
    private bool _firstRead = true, _loaded;
    private DateTime _lastRead = DateTime.MinValue;
    private (string Id, string Text, DateTime Until)? _low;
    private (string Id, DateTime Until)? _connected;

    public string? SectionTitle => "Accessories";
    public int SectionOrder => 50;

    private int Threshold => Settings.LowThreshold is 10 or 20 or 30 ? Settings.LowThreshold : 20;

    protected override void OnStart()
    {
        _generation++;
        _firstRead = true;
        _loaded = false;
        _devices = [];
        _wasConnected.Clear();
        _warned.Clear();
        _low = null;
        _connected = null;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        int gen = _generation;

        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(PollEvery);
            do await RefreshAsync(gen, token).ConfigureAwait(false);
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
        }, token).ContinueWith(_ => { }, TaskScheduler.Default);

        // Connection changes arrive right away through a watcher; the battery follows a few seconds after connecting.
        try
        {
            var watcher = DeviceInformation.CreateWatcher(BluetoothBatteries.PairedEndpoints, BluetoothBatteries.EndpointProperties,
                DeviceInformationKind.AssociationEndpoint);
            bool enumerated = false;
            watcher.Added += (_, _) => { if (enumerated) RefreshSoon(gen, token); };
            watcher.Removed += (_, _) => RefreshSoon(gen, token);
            watcher.Updated += (_, u) =>
            {
                if (u.Properties.ContainsKey(BluetoothBatteries.AepConnectedKey)) RefreshSoon(gen, token);
            };
            watcher.EnumerationCompleted += (_, _) => enumerated = true;
            watcher.Start();
            _watcher = watcher;
        }
        catch (Exception ex) { Log.Error("Island accessories: device watcher failed", ex); }
    }

    protected override void OnStop()
    {
        _generation++;
        _cts?.Cancel();
        _cts = null;
        var w = _watcher;
        _watcher = null;
        if (w is not null)
        {
            try { if (w.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) w.Stop(); }
            catch (Exception ex) { Log.Error("Island accessories: stopping the device watcher failed", ex); }
        }
        _low = null;
        _connected = null;
    }

    /// <summary>After a connection change: read again in 3 s (connection settled) and 15 s (battery reported).</summary>
    private void RefreshSoon(int gen, CancellationToken token)
    {
        foreach (var delay in new[] { 3, 15 })
            _ = Task.Delay(TimeSpan.FromSeconds(delay), token)
                .ContinueWith(_ => RefreshAsync(gen, token), token, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default)
                .Unwrap().ContinueWith(_ => { }, TaskScheduler.Default);
    }

    private async Task RefreshAsync(int gen, CancellationToken token)
    {
        try { await _gate.WaitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        try
        {
            var list = await BluetoothBatteries.ReadAsync().ConfigureAwait(false);
            if (!token.IsCancellationRequested)
                _ = Ctx.Dispatcher.BeginInvoke(() => { if (gen == _generation && IsRunning) Apply(list); });
        }
        catch (Exception ex) { Log.Error("Island accessories: reading Bluetooth batteries failed", ex); }
        finally { _gate.Release(); }
    }

    private void Apply(List<Accessory> list)
    {
        _lastRead = DateTime.UtcNow;
        _loaded = true;
        int threshold = Threshold;
        foreach (var d in list)
        {
            bool now = d.Connected == true;
            bool known = _wasConnected.TryGetValue(d.Id, out var before);
            if (d.Connected is bool c) _wasConnected[d.Id] = c;
            if (!_firstRead && now && (!known || !before) && Settings.ShowConnected)
                _connected = (d.Id, DateTime.UtcNow + ConnectedFor);

            if (!now || d.Battery is not int b) continue;
            if (b <= threshold && _warned.Add(d.Id))
            {
                var text = $"{Short(d.Name, 20)} {b}%";
                _low = (d.Id, text, DateTime.UtcNow + LowFor);
                Ctx.Tray.Notify("Battery low", $"{d.Name} is at {b}%.");
            }
            else if (b > threshold + 10) _warned.Remove(d.Id);
        }
        _firstRead = false;
        _devices = list;
        NotifyUpdated();
    }

    public IEnumerable<IslandActivity> Activities()
    {
        if (!IsRunning) yield break;
        var now = DateTime.UtcNow;
        if (_low is { } low)
        {
            if (now < low.Until)
                yield return new IslandActivity("accessories.low", 90, "🔋", low.Text, Accent: IslandStyle.Warn, Alert: true, OpenSection: "Accessories");
            else _low = null;
        }
        if (_connected is { } c)
        {
            if (now < c.Until && _devices.FirstOrDefault(d => d.Id == c.Id) is { } d)
            {
                var text = d.Battery is int b ? $"{Short(d.Name, 18)} · {b}%" : Short(d.Name, 26);
                yield return new IslandActivity("accessories.connected", 35, Glyph(d.Name), text, OpenSection: "Accessories");
            }
            else if (now >= c.Until) _connected = null;
        }
    }

    // ---------------------------------------------------------------- section

    public FrameworkElement? CreateSection()
    {
        if (IsRunning && DateTime.UtcNow - _lastRead > TimeSpan.FromSeconds(5) && _cts is { } cts)
        {
            int gen = _generation;
            var token = cts.Token;
            _ = Task.Run(() => RefreshAsync(gen, token));
        }

        var list = new StackPanel { Margin = new Thickness(4, 2, 4, 2) };
        var scroll = new ScrollViewer
        {
            Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        void Render()
        {
            list.Children.Clear();
            if (!_loaded)
            {
                list.Children.Add(IslandStyle.Label("Looking for Bluetooth devices…", 12, color: IslandStyle.Muted));
                return;
            }
            var devices = _devices
                .OrderByDescending(d => d.Connected == true)
                .ThenByDescending(d => d.Battery.HasValue)
                .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            if (devices.Count == 0)
            {
                list.Children.Add(IslandStyle.Label("No paired Bluetooth devices.", 13, color: IslandStyle.Muted));
                return;
            }
            foreach (var d in devices) list.Children.Add(DeviceRow(d));
            if (!devices.Any(d => d.Battery.HasValue && d.Connected != false))
            {
                var note = IslandStyle.Label("Windows only knows the battery of some Bluetooth devices.", 12, color: IslandStyle.Muted);
                note.TextWrapping = TextWrapping.Wrap;
                note.Margin = new Thickness(0, 6, 0, 0);
                list.Children.Add(note);
            }
        }
        return Bind(scroll, Render);
    }

    private FrameworkElement DeviceRow(Accessory d)
    {
        bool connected = d.Connected == true;
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8), Opacity = connected || d.Connected is null ? 1 : 0.6 };

        if (d.Battery is int b)
        {
            int threshold = Threshold;
            var color = b <= threshold ? IslandStyle.Bad : b <= threshold + 20 ? IslandStyle.Warn : IslandStyle.Good;
            var track = new Border { Width = 64, Height = 8, CornerRadius = new CornerRadius(4), Background = IslandStyle.Card, VerticalAlignment = VerticalAlignment.Center };
            track.Child = new Border { Width = 64 * b / 100.0, CornerRadius = new CornerRadius(4), Background = color, HorizontalAlignment = HorizontalAlignment.Left };
            var pct = IslandStyle.Label($"{b}%", 13, bold: true);
            pct.Width = 42;
            pct.TextAlignment = TextAlignment.Right;
            pct.VerticalAlignment = VerticalAlignment.Center;
            var right = new StackPanel { Orientation = Orientation.Horizontal, Children = { track, pct } };
            DockPanel.SetDock(right, Dock.Right);
            row.Children.Add(right);
        }

        var glyph = IslandStyle.Label(Glyph(d.Name), 16);
        glyph.Width = 28;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(glyph);

        string state = d.Connected switch
        {
            true => "Connected",
            false => d.Battery.HasValue ? "Not connected · last known level" : "Not connected",
            null => "Battery reported by Windows",
        };
        row.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                IslandStyle.Label(d.Name, 13),
                IslandStyle.Label(state, 11, color: connected ? IslandStyle.Good : IslandStyle.Muted),
            },
        });
        return row;
    }

    private static string Glyph(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.Contains("mouse") || n.Contains("mx ")) return "🖱";
        if (n.Contains("keyboard") || n.Contains("keys")) return "⌨";
        if (n.Contains("controller") || n.Contains("gamepad") || n.Contains("xbox")) return "🎮";
        if (n.Contains("watch") || n.Contains("band")) return "⌚";
        if (n.Contains("pen") || n.Contains("stylus")) return "🖊";
        if (n.Contains("speaker") || n.Contains("sound") || n.Contains("boom")) return "🔊";
        return "🎧";
    }

    private static string Short(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    // ---------------------------------------------------------------- settings

    public override FrameworkElement? CreateSettings() => Ui.Stack(
        Ui.Card(Ui.Stack(
            Ui.Row("Warn when a device drops to", Ui.Combo([10, 20, 30], Threshold, t => $"{t}%", t => { Settings.LowThreshold = t; SaveSettings(); }),
                "Once per charge: the warning comes back after the device charged 10% past the limit."),
            Ui.Toggle("Show the device and its battery when it connects", Settings.ShowConnected, v => { Settings.ShowConnected = v; SaveSettings(); }),
            Ui.Muted("Levels are read every minute from Windows. Windows only knows the battery of some Bluetooth devices " +
                     "(most headphones and many mice and keyboards)."))));
}
