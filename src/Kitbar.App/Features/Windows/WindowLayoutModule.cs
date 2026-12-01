// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Kitbar.Core.Layout;

namespace Kitbar.App.Features.Windows;

public sealed class WindowLayoutSettings
{
    public Dictionary<string, string> Shortcuts { get; set; } = new(WindowLayoutModule.DefaultShortcuts);
    /// <summary>Space around snapped windows, in DIPs.</summary>
    public int Gap { get; set; } = 0;
    // Off by default: Alt+click means something in many apps (VS Code multi-cursor, Blender, Photoshop).
    public bool AltDragMove { get; set; }
    public bool AltRightDragResize { get; set; }
    /// <summary>Bumped when default shortcuts change, so early test builds' defaults get replaced.</summary>
    public int DefaultsVersion { get; set; } = WindowLayoutModule.CurrentDefaultsVersion;
}

/// <summary>
/// Snap shortcuts that cycle ½ → ⅓ → ⅔, corners, center, almost-maximize, move between displays and undo,
/// plus Alt+drag to move and Alt+right-drag to resize any window from anywhere inside it.
/// </summary>
public sealed class WindowLayoutModule(FeatureContext ctx) : FeatureModule<WindowLayoutSettings>(ctx, "windowLayout")
{
    public const int CurrentDefaultsVersion = 2;

    // Ctrl+Win+Alt: three keys side by side, free in common apps, and never an AltGr character
    // (Ctrl+Alt+letter types ć, ł… on many layouts; Ctrl+Alt+Up/Down adds cursors in VS Code).
    // Moving to another display is left to Windows' own Win+Shift+Left/Right.
    public static readonly IReadOnlyDictionary<string, string> DefaultShortcuts = new Dictionary<string, string>
    {
        ["Left"] = "Ctrl+Alt+Win+Left", ["Right"] = "Ctrl+Alt+Win+Right", ["Top"] = "Ctrl+Alt+Win+Up", ["Bottom"] = "Ctrl+Alt+Win+Down",
        ["TopLeft"] = "Ctrl+Alt+Win+U", ["TopRight"] = "Ctrl+Alt+Win+I", ["BottomLeft"] = "Ctrl+Alt+Win+J", ["BottomRight"] = "Ctrl+Alt+Win+K",
        ["Maximize"] = "Ctrl+Alt+Win+Return", ["AlmostMaximize"] = "Ctrl+Alt+Win+M", ["Center"] = "Ctrl+Alt+Win+C",
        ["Restore"] = "Ctrl+Alt+Win+Back", ["NextDisplay"] = "", ["PreviousDisplay"] = "",
    };

    private static readonly (string Key, string Label)[] Labels =
    [
        ("Left", "Left (press again: ⅓, ⅔)"), ("Right", "Right (press again: ⅓, ⅔)"), ("Top", "Top half"), ("Bottom", "Bottom half"),
        ("TopLeft", "Top-left quarter"), ("TopRight", "Top-right quarter"), ("BottomLeft", "Bottom-left quarter"), ("BottomRight", "Bottom-right quarter"),
        ("Maximize", "Maximize (fill work area)"), ("AlmostMaximize", "Almost maximize"), ("Center", "Center"),
        ("Restore", "Undo: back to where it was"), ("NextDisplay", "Move to next display"), ("PreviousDisplay", "Move to previous display"),
    ];

    private readonly Dictionary<IntPtr, (LayoutAction Action, int Step, Box Result)> _last = new();
    private readonly Dictionary<IntPtr, Box> _original = new();
    private Drag? _drag; // hook thread only

    protected override void OnStart()
    {
        if (Settings.DefaultsVersion < CurrentDefaultsVersion)
        {
            Settings.Shortcuts = new(DefaultShortcuts);
            Settings.AltDragMove = Settings.AltRightDragResize = false;
            Settings.DefaultsVersion = CurrentDefaultsVersion;
            SaveSettings();
        }
        foreach (var (key, _) in Labels)
        {
            var combo = Settings.Shortcuts.GetValueOrDefault(key, DefaultShortcuts[key]);
            Hotkey(combo, () => Perform(key));
        }
        if (Settings.AltDragMove || Settings.AltRightDragResize) Track(Ctx.Mouse.Subscribe(OnMouse, priority: 100));
    }

    protected override void OnStop() => _drag = null;

    private static IntPtr TargetWindow()
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero || WindowInfo.IsShellWindow(hwnd) || Native.IsIconic(hwnd)) return IntPtr.Zero;
        return hwnd;
    }

    private static Box ToBox(Native.RECT r) => new(r.Left, r.Top, r.Width, r.Height);

    private void Perform(string key)
    {
        var hwnd = TargetWindow();
        if (hwnd == IntPtr.Zero) return;
        switch (key)
        {
            case "Restore": Restore(hwnd); return;
            case "NextDisplay": MoveToDisplay(hwnd, +1); return;
            case "PreviousDisplay": MoveToDisplay(hwnd, -1); return;
        }
        if (!Enum.TryParse<LayoutAction>(key, out var action)) return;

        if (Native.IsZoomed(hwnd)) Native.ShowWindow(hwnd, Native.SW_RESTORE);
        var wa = ToBox(WindowInfo.MonitorOf(hwnd).rcWork);
        var current = ToBox(WindowInfo.VisibleBounds(hwnd));
        bool repeated = _last.TryGetValue(hwnd, out var last) && last.Action == action && Near(current, last.Result);
        bool atLayout = _last.TryGetValue(hwnd, out last) && Near(current, last.Result);
        if (!atLayout) _original[hwnd] = current; // remember where it was before we started arranging it

        int step = LayoutMath.NextStep(repeated, repeated ? last.Step : 0, action);
        double gap = Settings.Gap * Native.GetDpiForWindow(hwnd) / 96.0;
        var target = LayoutMath.Compute(action, wa, current, gap, step);
        Place(hwnd, target);
        _last[hwnd] = (action, step, target);
        Cleanup();
    }

    private void Restore(IntPtr hwnd)
    {
        if (!_original.Remove(hwnd, out var original)) { Osd.Show("Nothing to undo for this window"); return; }
        if (Native.IsZoomed(hwnd)) Native.ShowWindow(hwnd, Native.SW_RESTORE);
        Place(hwnd, original);
        _last.Remove(hwnd);
    }

    private void MoveToDisplay(IntPtr hwnd, int direction)
    {
        var monitors = WindowInfo.Monitors().Select(WindowInfo.Info).OrderBy(m => m.rcMonitor.Left).ThenBy(m => m.rcMonitor.Top).ToList();
        if (monitors.Count < 2) { Osd.Show("Only one display connected"); return; }
        var currentName = WindowInfo.MonitorOf(hwnd).szDevice;
        int index = Math.Max(0, monitors.FindIndex(m => m.szDevice == currentName));
        var target = monitors[(index + direction + monitors.Count) % monitors.Count];
        bool wasMaximized = Native.IsZoomed(hwnd);
        if (wasMaximized) Native.ShowWindow(hwnd, Native.SW_RESTORE);
        var moved = LayoutMath.Translate(ToBox(WindowInfo.VisibleBounds(hwnd)), ToBox(monitors[index].rcWork), ToBox(target.rcWork));
        Place(hwnd, moved);
        if (wasMaximized) Native.ShowWindow(hwnd, 3 /* SW_MAXIMIZE */);
        _last.Remove(hwnd);
    }

    private static void Place(IntPtr hwnd, Box b) =>
        WindowInfo.PlaceVisible(hwnd, (int)Math.Round(b.X), (int)Math.Round(b.Y), (int)Math.Round(b.Width), (int)Math.Round(b.Height));

    private static bool Near(Box a, Box b) =>
        Math.Abs(a.X - b.X) <= 3 && Math.Abs(a.Y - b.Y) <= 3 && Math.Abs(a.Width - b.Width) <= 3 && Math.Abs(a.Height - b.Height) <= 3;

    private void Cleanup()
    {
        if (_last.Count < 200) return;
        foreach (var dead in _last.Keys.Where(h => !Native.IsWindowVisible(h)).ToList()) { _last.Remove(dead); _original.Remove(dead); }
    }

    // ---------------- Alt+drag (hook thread) ----------------

    private sealed class Drag
    {
        public IntPtr Window;
        public bool Resize;
        public int StartX, StartY;
        public Native.RECT Start;
        public bool Left, Top; // which edges a resize moves
        public int UpMessage;
    }

    private bool OnMouse(MouseEvent e)
    {
        if (e.IsInjected) return false;
        if (_drag is { } d)
        {
            if (e.Message == Native.WM_MOUSEMOVE) { Update(d, e.X, e.Y); return false; }
            if (e.Message == d.UpMessage) { _drag = null; return true; }
            // A new press means we missed the release (UAC prompt, lock screen…): end the drag and let the click through.
            if (e.Message is Native.WM_LBUTTONDOWN or Native.WM_RBUTTONDOWN or Native.WM_MBUTTONDOWN or Native.WM_XBUTTONDOWN) _drag = null;
            else return false;
        }

        bool left = e.Message == Native.WM_LBUTTONDOWN && Settings.AltDragMove;
        bool right = e.Message == Native.WM_RBUTTONDOWN && Settings.AltRightDragResize;
        if (!left && !right) return false;
        if (!KeyboardText.IsDown(0x12) || KeyboardText.IsDown(0x11) || KeyboardText.IsDown(0x10) || KeyboardText.IsDown(0x5B) || KeyboardText.IsDown(0x5C))
            return false;

        var hwnd = WindowInfo.RootAt(e.X, e.Y);
        if (hwnd == IntPtr.Zero || WindowInfo.IsShellWindow(hwnd) || WindowInfo.IsProtectedFromUs(hwnd)) return false;

        if (Native.IsZoomed(hwnd))
        {
            if (right) return false; // resizing a maximized window makes no sense
            var placement = new Native.WINDOWPLACEMENT { length = System.Runtime.InteropServices.Marshal.SizeOf<Native.WINDOWPLACEMENT>() };
            Native.GetWindowPlacement(hwnd, ref placement);
            Native.ShowWindowAsync(hwnd, Native.SW_RESTORE);
            var n = placement.rcNormal;
            // keep the pointer over the same relative spot of the restored window
            int w = n.Width, h = n.Height;
            var start = new Native.RECT { Left = e.X - w / 2, Top = e.Y - 10, Right = e.X - w / 2 + w, Bottom = e.Y - 10 + h };
            _drag = new Drag { Window = hwnd, StartX = e.X, StartY = e.Y, Start = start, UpMessage = Native.WM_LBUTTONUP };
        }
        else
        {
            Native.GetWindowRect(hwnd, out var r);
            _drag = new Drag
            {
                Window = hwnd, Resize = right, StartX = e.X, StartY = e.Y, Start = r,
                Left = e.X < r.Left + r.Width / 2, Top = e.Y < r.Top + r.Height / 2,
                UpMessage = right ? Native.WM_RBUTTONUP : Native.WM_LBUTTONUP,
            };
        }
        InputSender.Post(() => InputSender.Chord(0xE8)); // stops the Alt release from opening the app's menu
        return true;
    }

    private static void Update(Drag d, int x, int y)
    {
        int dx = x - d.StartX, dy = y - d.StartY;
        const uint flags = Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_ASYNCWINDOWPOS;
        var s = d.Start;
        if (!d.Resize)
        {
            Native.SetWindowPos(d.Window, IntPtr.Zero, s.Left + dx, s.Top + dy, 0, 0, flags | Native.SWP_NOSIZE);
            return;
        }
        int left = s.Left, top = s.Top, right = s.Right, bottom = s.Bottom;
        if (d.Left) left = Math.Min(s.Left + dx, s.Right - 120); else right = Math.Max(s.Right + dx, s.Left + 120);
        if (d.Top) top = Math.Min(s.Top + dy, s.Bottom - 80); else bottom = Math.Max(s.Bottom + dy, s.Top + 80);
        Native.SetWindowPos(d.Window, IntPtr.Zero, left, top, right - left, bottom - top, flags);
    }

    // ---------------- UI ----------------

    public override FrameworkElement CreateSettings()
    {
        var rows = Ui.Stack();
        foreach (var (key, label) in Labels)
        {
            var box = new HotkeyBox(Settings.Shortcuts.GetValueOrDefault(key, DefaultShortcuts[key]));
            box.HotkeyChanged += s => { Settings.Shortcuts[key] = s; SaveAndRestart(); };
            rows.Children.Add(Ui.Row(label, box));
        }
        return Ui.Stack(
            Ui.Card(Ui.Stack(
                Ui.Toggle("Alt + drag anywhere in a window to move it", Settings.AltDragMove, v => { Settings.AltDragMove = v; SaveAndRestart(); }),
                Ui.Toggle("Alt + right-drag to resize it from the nearest corner", Settings.AltRightDragResize, v => { Settings.AltRightDragResize = v; SaveAndRestart(); }),
                Ui.Row("Gap between snapped windows", Ui.Combo([0, 4, 8, 12, 16], Settings.Gap, g => g == 0 ? "None" : $"{g} px", g => { Settings.Gap = g; SaveSettings(); })))),
            Ui.Card(rows, "Shortcuts"),
            Ui.Muted("Windows' own Snap (Win+arrows, drag to edges) keeps working alongside these."),
            Ui.Button("Reset shortcuts to defaults", () => { Settings.Shortcuts = new(DefaultShortcuts); SaveAndRestart(); }));
    }

    public override FrameworkElement CreateTile() => Ui.Stack(
        Ui.Muted("Ctrl+Alt+Win+←/→ snaps left/right (again for ⅓, ⅔) · +Enter maximizes · +Backspace undoes"),
        Ui.Muted(Settings.AltDragMove ? "Alt+drag moves any window, Alt+right-drag resizes it." : ""));
}
