// SPDX-License-Identifier: GPL-3.0-or-later
using System.Management;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Kitbar.App.UI;

namespace Kitbar.App.Features.Display;

public sealed class DisplaysSettings
{
    public bool ExtraDimming { get; set; } = true;
    public int Step { get; set; } = 10;
    public string BrighterShortcut { get; set; } = "Ctrl+Alt+PageUp";
    public string DimmerShortcut { get; set; } = "Ctrl+Alt+PageDown";
}

/// <summary>One monitor. Level: 0–100 hardware brightness; below 0 (or when hardware control is unavailable) a dark overlay dims it.</summary>
internal sealed class Screen
{
    public required string Device { get; init; }
    public required string Name { get; init; }
    public required Native.RECT Bounds { get; init; }
    public IntPtr Physical { get; init; }   // DDC/CI handle (external monitors)
    public string? WmiInstance { get; init; } // laptop panel
    public uint Min { get; init; }
    public uint Max { get; init; } = 100;
    public bool Hardware => Physical != IntPtr.Zero || WmiInstance is not null;
    public int Level { get; set; } = 100;
}

/// <summary>Brightness for every display: DDC/CI for external monitors, the driver for laptop screens, a dimming overlay for everything else.</summary>
public sealed class DisplaysModule(FeatureContext ctx) : FeatureModule<DisplaysSettings>(ctx, "displays"), ICommandProvider
{
    private readonly object _gate = new();
    private List<Screen> _screens = [];
    private Native.PHYSICAL_MONITOR[] _handles = [];
    private readonly Dictionary<string, DimOverlay> _overlays = new();
    private readonly Dictionary<string, int> _pending = new();
    private readonly SemaphoreSlim _io = new(1, 1);
    private bool _scanning;

    protected override void OnStart()
    {
        Hotkey(Settings.BrighterShortcut, () => StepAll(+1));
        Hotkey(Settings.DimmerShortcut, () => StepAll(-1));
        _ = ScanAsync();
    }

    protected override void OnStop()
    {
        foreach (var o in _overlays.Values) o.Close();
        _overlays.Clear();
        lock (_pending) _pending.Clear();
        bool gotIo = _io.Wait(TimeSpan.FromSeconds(3)); // let an in-flight DDC write finish before handles go away
        try
        {
            DestroyHandles();
        }
        finally { if (gotIo) _io.Release(); }
    }

    private void DestroyHandles()
    {
        lock (_gate)
        {
            if (_handles.Length > 0) Native.DestroyPhysicalMonitors((uint)_handles.Length, _handles);
            _handles = [];
            _screens = [];
        }
    }

    private int MinLevel(Screen s) => s.Hardware ? (Settings.ExtraDimming ? -50 : 0) : 0;

    private async Task ScanAsync()
    {
        if (_scanning) return;
        _scanning = true;
        try
        {
            await _io.WaitAsync();
            try
            {
                var (screens, handles) = await Task.Run(Scan);
                if (!IsRunning)
                {
                    if (handles.Length > 0) Native.DestroyPhysicalMonitors((uint)handles.Length, handles);
                    return;
                }
                lock (_gate)
                {
                    if (_handles.Length > 0) Native.DestroyPhysicalMonitors((uint)_handles.Length, _handles);
                    // keep software dim levels for displays we already knew
                    foreach (var s in screens)
                        if (_screens.FirstOrDefault(o => o.Device == s.Device) is { } old && (old.Level < 0 || !s.Hardware)) s.Level = old.Level;
                    _screens = screens;
                    _handles = handles;
                }
            }
            finally { _io.Release(); }
            NotifyUpdated();
        }
        catch (Exception ex) { Log.Error("Display scan failed", ex); }
        finally { _scanning = false; }
    }

    internal static (List<Screen>, Native.PHYSICAL_MONITOR[]) Scan()
    {
        var screens = new List<Screen>();
        var allHandles = new List<Native.PHYSICAL_MONITOR>();
        var wmi = InternalPanels();
        foreach (var monitor in WindowInfo.Monitors())
        {
            var info = WindowInfo.Info(monitor);
            var dd = new Native.DISPLAY_DEVICE { cb = System.Runtime.InteropServices.Marshal.SizeOf<Native.DISPLAY_DEVICE>() };
            Native.EnumDisplayDevices(info.szDevice, 0, ref dd, 1 /* EDD_GET_DEVICE_INTERFACE_NAME */);
            var model = ModelCode(dd.DeviceID);
            string name = string.IsNullOrWhiteSpace(dd.DeviceString) ? info.szDevice : dd.DeviceString;

            IntPtr physical = IntPtr.Zero;
            uint min = 0, max = 100, cur = 100;
            if (Native.GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out var count) && count > 0)
            {
                var handles = new Native.PHYSICAL_MONITOR[count];
                if (Native.GetPhysicalMonitorsFromHMONITOR(monitor, count, handles))
                {
                    allHandles.AddRange(handles);
                    if (Native.GetMonitorBrightness(handles[0].hPhysicalMonitor, out min, out cur, out max) && max > min)
                        physical = handles[0].hPhysicalMonitor;
                    if (!string.IsNullOrWhiteSpace(handles[0].szPhysicalMonitorDescription) && handles[0].szPhysicalMonitorDescription != "Generic PnP Monitor")
                        name = handles[0].szPhysicalMonitorDescription;
                }
            }
            string? wmiInstance = null;
            if (physical == IntPtr.Zero && model is not null && wmi.FirstOrDefault(w => w.Instance.Contains(model, StringComparison.OrdinalIgnoreCase)) is { Instance: not null } panel)
            {
                wmiInstance = panel.Instance;
                cur = panel.Level;
                min = 0; max = 100;
                name = "Built-in display";
            }
            int level = physical != IntPtr.Zero || wmiInstance is not null ? (int)Math.Round((cur - min) * 100.0 / Math.Max(1, max - min)) : 100;
            screens.Add(new Screen
            {
                Device = info.szDevice, Name = name, Bounds = info.rcMonitor, Physical = physical, WmiInstance = wmiInstance,
                Min = min, Max = max, Level = level,
            });
        }
        return (screens, allHandles.ToArray());
    }

    /// <summary>"\\?\DISPLAY#BOE0A1C#..." → "BOE0A1C".</summary>
    private static string? ModelCode(string? deviceId)
    {
        if (string.IsNullOrEmpty(deviceId)) return null;
        var parts = deviceId.Split('#', '\\');
        int i = Array.FindIndex(parts, p => p.Equals("DISPLAY", StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < parts.Length ? parts[i + 1] : null;
    }

    private static List<(string Instance, uint Level)> InternalPanels()
    {
        var list = new List<(string, uint)>();
        try
        {
            using var s = new ManagementObjectSearcher(@"root\wmi", "SELECT InstanceName, CurrentBrightness FROM WmiMonitorBrightness");
            foreach (var o in s.Get()) list.Add(((string)o["InstanceName"], Convert.ToUInt32(o["CurrentBrightness"])));
        }
        catch (Exception) { /* desktop PCs have none */ }
        return list;
    }

    private void StepAll(int direction)
    {
        List<Screen> screens;
        lock (_gate) screens = _screens.ToList();
        foreach (var s in screens) SetLevel(s, Math.Clamp(s.Level + direction * Settings.Step, MinLevel(s), 100));
        if (screens.Count > 0) Osd.Show($"☀ {string.Join("  ·  ", screens.Select(s => $"{s.Level}%"))}");
        NotifyUpdated();
    }

    private void SetLevel(Screen s, int level)
    {
        s.Level = level;
        double dim = s.Hardware ? (level < 0 ? -level / 50.0 * 0.8 : 0) : (100 - level) / 100.0 * 0.8;
        SetOverlay(s, dim);
        if (!s.Hardware) return;
        lock (_pending)
        {
            bool idle = !_pending.ContainsKey(s.Device);
            _pending[s.Device] = Math.Max(0, level);
            if (!idle) return; // a writer is already running and will pick up the latest value
        }
        _ = Task.Run(async () =>
        {
            await _io.WaitAsync();
            try
            {
                while (true)
                {
                    int value;
                    lock (_pending)
                    {
                        if (!_pending.Remove(s.Device, out value)) return;
                    }
                    if (!IsRunning) return;
                    Write(s, value);
                    await Task.Delay(60);
                }
            }
            catch (Exception ex) { Log.Error($"Setting brightness on {s.Name} failed", ex); }
            finally { _io.Release(); }
        });
    }

    private static void Write(Screen s, int level)
    {
        if (s.Physical != IntPtr.Zero)
        {
            uint raw = (uint)Math.Round(s.Min + (s.Max - s.Min) * level / 100.0);
            Native.SetMonitorBrightness(s.Physical, raw);
        }
        else if (s.WmiInstance is not null)
        {
            using var methods = new ManagementObjectSearcher(@"root\wmi", $"SELECT * FROM WmiMonitorBrightnessMethods WHERE InstanceName = '{s.WmiInstance.Replace("\\", "\\\\").Replace("'", "")}'");
            foreach (ManagementObject m in methods.Get())
                using (m) m.InvokeMethod("WmiSetBrightness", [(uint)1, (byte)level]);
        }
    }

    private void SetOverlay(Screen s, double opacity)
    {
        if (opacity <= 0.001)
        {
            if (_overlays.Remove(s.Device, out var o)) o.Close();
            return;
        }
        if (!_overlays.TryGetValue(s.Device, out var overlay))
            _overlays[s.Device] = overlay = new DimOverlay(s.Bounds);
        overlay.Dim(opacity);
    }

    public IEnumerable<CommandItem> Commands() =>
    [
        new("Brighter displays", Settings.BrighterShortcut, _ => StepAll(+1), Id: "displays.brighter"),
        new("Dimmer displays", Settings.DimmerShortcut, _ => StepAll(-1), Id: "displays.dimmer"),
    ];

    public override FrameworkElement CreateTile()
    {
        var list = new StackPanel();
        void Fill()
        {
            list.Children.Clear();
            List<Screen> screens;
            lock (_gate) screens = _screens.ToList();
            if (screens.Count == 0) { list.Children.Add(Ui.Muted("Looking for displays…")); return; }
            foreach (var s in screens)
            {
                var slider = new Slider { Minimum = MinLevel(s), Maximum = 100, Value = s.Level, SmallChange = 5, LargeChange = 10, IsMoveToPointEnabled = true };
                var pct = Ui.Muted($"{s.Level}%");
                pct.Width = 40;
                pct.TextAlignment = TextAlignment.Right;
                slider.ValueChanged += (_, e) => { var v = (int)Math.Round(e.NewValue); pct.Text = $"{v}%"; SetLevel(s, v); };
                var line = new DockPanel();
                DockPanel.SetDock(pct, Dock.Right);
                line.Children.Add(pct);
                line.Children.Add(slider);
                var note = s.Hardware ? (MinLevel(s) < 0 ? "below 0% adds extra dimming" : "") : "no hardware control: dims with an overlay";
                list.Children.Add(Ui.Stack(Ui.Label(s.Name), line, note.Length > 0 ? Ui.Muted(note) : null));
                ((FrameworkElement)list.Children[^1]).Margin = new Thickness(0, 0, 0, 8);
            }
        }
        var root = Ui.Stack(list, Ui.Muted($"{Settings.BrighterShortcut} / {Settings.DimmerShortcut} change all displays."), Ui.Spacer(4),
            Ui.Button("Rescan displays", () => _ = ScanAsync()));
        return Bind(root, Fill);
    }

    public override FrameworkElement CreateSettings()
    {
        var up = new HotkeyBox(Settings.BrighterShortcut);
        up.HotkeyChanged += s => { Settings.BrighterShortcut = s; SaveAndRestart(); };
        var down = new HotkeyBox(Settings.DimmerShortcut);
        down.HotkeyChanged += s => { Settings.DimmerShortcut = s; SaveAndRestart(); };
        return Ui.Card(Ui.Stack(
            Ui.Row("Brighter", up),
            Ui.Row("Dimmer", down),
            Ui.Row("Step", Ui.Combo([5, 10, 20], Settings.Step, s => $"{s}%", s => { Settings.Step = s; SaveSettings(); })),
            Ui.Toggle("Allow dimming below a monitor's minimum (adds a dark overlay)", Settings.ExtraDimming, v => { Settings.ExtraDimming = v; SaveSettings(); NotifyUpdated(); }),
            Ui.Muted("External monitors need DDC/CI turned on in their on-screen menu. TVs and some docks don't support it; those get overlay dimming.")));
    }

    /// <summary>A click-through black layer over one display.</summary>
    private sealed class DimOverlay : Window
    {
        private readonly Native.RECT _bounds;

        public DimOverlay(Native.RECT bounds)
        {
            _bounds = bounds;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Black;
            Opacity = 0;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            Left = -32000;
            Width = Height = 10;
            SourceInitialized += (_, _) =>
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                var ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
                Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
                Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, _bounds.Left, _bounds.Top, _bounds.Width, _bounds.Height, Native.SWP_NOACTIVATE);
            };
            Show();
        }

        public void Dim(double opacity) => Opacity = Math.Clamp(opacity, 0, 0.85);
    }
}
