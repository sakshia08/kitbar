// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;
using NAudio.CoreAudioApi;

namespace Kitbar.App.Features.Sound;

public sealed class VolumeMixerSettings
{
    /// <summary>Process names pinned to the top, in this order.</summary>
    public List<string> Pinned { get; set; } = [];
    public bool ShowSystemSounds { get; set; } = true;
}

public sealed record AppAudio(string Key, string Name, string? ExePath, float Volume, bool Muted, bool Active);

/// <summary>Per-app volume for the current output device, with pinning. Windows caps app volume at 100%.</summary>
public sealed class VolumeMixerModule(FeatureContext ctx) : FeatureModule<VolumeMixerSettings>(ctx, "mixer")
{
    private const string SystemKey = "#system";
    private static readonly Dictionary<string, ImageSource?> Icons = new(StringComparer.OrdinalIgnoreCase);

    protected override void OnStart() { }

    // ---- Core Audio (UI thread)

    private static List<AppAudio> ReadSessions()
    {
        using var en = new MMDeviceEnumerator();
        if (!en.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return [];
        using var device = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var sessions = device.AudioSessionManager.Sessions;
        var byKey = new Dictionary<string, AppAudio>();
        for (int i = 0; i < sessions.Count; i++)
        {
            using var s = sessions[i];
            if (s.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateExpired) continue;
            string key, name;
            string? path = null;
            if (s.IsSystemSoundsSession) { key = SystemKey; name = "System sounds"; }
            else
            {
                try
                {
                    using var p = Process.GetProcessById((int)s.GetProcessID);
                    key = p.ProcessName;
                    try { path = p.MainModule?.FileName; } catch (Exception) { }
                    name = Describe(p, path);
                }
                catch (ArgumentException) { continue; } // process ended
            }
            bool active = s.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive;
            var entry = new AppAudio(key, name, path, s.SimpleAudioVolume.Volume, s.SimpleAudioVolume.Mute, active);
            byKey[key] = byKey.TryGetValue(key, out var prev) ? prev with { Active = prev.Active || active } : entry;
        }
        return byKey.Values.ToList();
    }

    private static string Describe(Process p, string? path)
    {
        if (!string.IsNullOrEmpty(p.MainWindowTitle) && p.MainWindowTitle.Length < 40 && path is null) return p.MainWindowTitle;
        if (path is not null)
        {
            try
            {
                var d = FileVersionInfo.GetVersionInfo(path).FileDescription;
                if (!string.IsNullOrWhiteSpace(d)) return d.Trim();
            }
            catch (Exception) { }
        }
        return p.ProcessName;
    }

    /// <summary>Applies to every session of the app (browsers open several).</summary>
    private static void Change(string key, Action<SimpleAudioVolume> change)
    {
        using var en = new MMDeviceEnumerator();
        using var device = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var sessions = device.AudioSessionManager.Sessions;
        for (int i = 0; i < sessions.Count; i++)
        {
            using var s = sessions[i];
            bool match = key == SystemKey ? s.IsSystemSoundsSession : !s.IsSystemSoundsSession && NameOf(s) == key;
            if (match) change(s.SimpleAudioVolume);
        }
    }

    private static string? NameOf(AudioSessionControl s)
    {
        try { using var p = Process.GetProcessById((int)s.GetProcessID); return p.ProcessName; }
        catch (ArgumentException) { return null; }
    }

    private static (float Level, bool Muted)? Master()
    {
        using var en = new MMDeviceEnumerator();
        if (!en.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return null;
        using var d = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        return (d.AudioEndpointVolume.MasterVolumeLevelScalar, d.AudioEndpointVolume.Mute);
    }

    private static void SetMaster(float? level = null, bool? mute = null)
    {
        using var en = new MMDeviceEnumerator();
        using var d = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        if (level is { } l) d.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(l, 0, 1);
        if (mute is { } m) d.AudioEndpointVolume.Mute = m;
    }

    private static ImageSource? IconFor(string? path)
    {
        if (path is null) return null;
        if (Icons.TryGetValue(path, out var cached)) return cached;
        ImageSource? img = null;
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon is not null)
            {
                img = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
                img.Freeze();
            }
        }
        catch (Exception) { }
        return Icons[path] = img;
    }

    // ---- UI

    public override FrameworkElement CreateTile()
    {
        var rows = new StackPanel();
        var view = new Dictionary<string, Row>();
        var masterRow = new Row("Master volume", null, pinned: null);
        masterRow.Changed += v => Run(() => SetMaster(level: (float)v));
        masterRow.MuteToggled += m => Run(() => SetMaster(mute: m));
        var root = Ui.Stack(masterRow.Element, new Border { Height = 1, Margin = new Thickness(0, 8, 0, 8), Opacity = 0.3, Background = Brushes.Gray }, rows,
            Ui.Muted("Pin apps to keep them on top. Windows limits each app to 100%."));

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        List<string> shownOrder = [];
        void Refresh()
        {
            if (root.IsMouseCaptureWithin) return; // a slider is being dragged: don't touch the tree
            try
            {
                if (Master() is { } m) masterRow.Set(m.Level, m.Muted);
                var apps = ReadSessions().Where(a => Settings.ShowSystemSounds || a.Key != SystemKey).ToList();
                var ordered = apps.OrderBy(a => Settings.Pinned.IndexOf(a.Key) is var i && i >= 0 ? i : int.MaxValue)
                                  .ThenByDescending(a => a.Active).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
                foreach (var gone in view.Keys.Except(ordered.Select(a => a.Key)).ToList()) view.Remove(gone);
                var order = ordered.Select(a => a.Key).ToList();
                bool rebuild = !order.SequenceEqual(shownOrder);
                shownOrder = order;
                if (rebuild) rows.Children.Clear();
                foreach (var a in ordered)
                {
                    if (!view.TryGetValue(a.Key, out var row))
                    {
                        var key = a.Key;
                        row = new Row(a.Name, IconFor(a.ExePath), pinned: Settings.Pinned.Contains(key));
                        row.Changed += v => Run(() => Change(key, s => s.Volume = (float)v));
                        row.MuteToggled += m => Run(() => Change(key, s => s.Mute = m));
                        row.PinToggled += p =>
                        {
                            Settings.Pinned.Remove(key);
                            if (p) Settings.Pinned.Add(key);
                            SaveSettings();
                            shownOrder = [];
                            Refresh();
                        };
                        view[a.Key] = row;
                    }
                    row.Set(a.Volume, a.Muted);
                    row.Element.Opacity = a.Active ? 1 : 0.6;
                    if (rebuild) rows.Children.Add(row.Element);
                }
                if (rebuild && ordered.Count == 0) rows.Children.Add(Ui.Muted("No apps are using sound right now."));
            }
            catch (Exception ex) { Log.Error("Mixer refresh failed", ex); }
        }
        timer.Tick += (_, _) => Refresh();
        root.Loaded += (_, _) => { Refresh(); timer.Start(); };
        root.Unloaded += (_, _) => timer.Stop();
        root.IsVisibleChanged += (_, e) => { if ((bool)e.NewValue) { Refresh(); timer.Start(); } else timer.Stop(); };
        return root;
    }

    public override FrameworkElement CreateSettings() => Ui.Card(Ui.Stack(
        Ui.Toggle("Show system sounds", Settings.ShowSystemSounds, v => { Settings.ShowSystemSounds = v; SaveSettings(); }),
        Ui.Spacer(),
        Ui.Label($"Pinned: {(Settings.Pinned.Count == 0 ? "none" : string.Join(", ", Settings.Pinned))}"),
        Ui.Button("Unpin all", () => { Settings.Pinned.Clear(); SaveSettings(); }),
        Ui.Muted("Want a different output per app? Windows has that built in: Settings → System → Sound → Volume mixer.")));

    /// <summary>One line: icon, name, slider, mute and pin buttons. Ignores refreshes while being dragged.</summary>
    private sealed class Row
    {
        private readonly Slider _slider = new() { Minimum = 0, Maximum = 1, SmallChange = 0.02, LargeChange = 0.1, VerticalAlignment = VerticalAlignment.Center };
        private readonly ToggleButton _mute = new() { Content = "", Width = 32, Padding = new Thickness(0, 3, 0, 3), ToolTip = "Mute" };
        private readonly TextBlock _percent = Ui.Muted("");
        private bool _updating;

        public event Action<double>? Changed;
        public event Action<bool>? MuteToggled;
        public event Action<bool>? PinToggled;
        public FrameworkElement Element { get; }

        public Row(string name, ImageSource? icon, bool? pinned)
        {
            _mute.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            _slider.ValueChanged += (_, e) => { _percent.Text = $"{e.NewValue * 100:0}%"; if (!_updating) Changed?.Invoke(e.NewValue); };
            _mute.Checked += (_, _) => { _mute.Content = ""; if (!_updating) MuteToggled?.Invoke(true); };
            _mute.Unchecked += (_, _) => { _mute.Content = ""; if (!_updating) MuteToggled?.Invoke(false); };
            _percent.Width = 38;
            _percent.TextAlignment = TextAlignment.Right;
            _percent.VerticalAlignment = VerticalAlignment.Center;
            _percent.Margin = new Thickness(4, 0, 4, 0);

            var header = new DockPanel();
            if (icon is not null)
            {
                var img = new Image { Source = icon, Width = 18, Height = 18, Margin = new Thickness(0, 0, 6, 0) };
                DockPanel.SetDock(img, Dock.Left);
                header.Children.Add(img);
            }
            if (pinned is bool p)
            {
                var pin = new ToggleButton
                {
                    Content = "", IsChecked = p, Width = 28, Padding = new Thickness(0, 2, 0, 2), ToolTip = "Pin to top",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11,
                };
                pin.Checked += (_, _) => PinToggled?.Invoke(true);
                pin.Unchecked += (_, _) => PinToggled?.Invoke(false);
                DockPanel.SetDock(pin, Dock.Right);
                header.Children.Add(pin);
            }
            var label = Ui.Label(name);
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            header.Children.Add(label);

            var line = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
            DockPanel.SetDock(_mute, Dock.Right);
            DockPanel.SetDock(_percent, Dock.Right);
            line.Children.Add(_mute);
            line.Children.Add(_percent);
            line.Children.Add(_slider);
            Element = Ui.Stack(header, line);
            Element.Margin = new Thickness(0, 0, 0, 8);
        }

        public void Set(float volume, bool muted)
        {
            if (_slider.IsMouseCaptureWithin || _slider.IsKeyboardFocusWithin) return;
            _updating = true;
            _slider.Value = volume;
            _percent.Text = $"{volume * 100:0}%";
            _mute.IsChecked = muted;
            _updating = false;
        }
    }
}
