// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Kitbar.App.UI;

namespace Kitbar.App.Features.Mouse;

public sealed class MouseButtonsSettings
{
    /// <summary>Button name → shortcut ("" = normal behavior). Buttons: Back, Forward, Middle, TiltLeft, TiltRight.</summary>
    public Dictionary<string, string> Mappings { get; set; } = new();
}

/// <summary>Extra mouse buttons and side-tilt directions press a chosen key combination.</summary>
public sealed class MouseButtonsModule(FeatureContext ctx) : MouseFeature<MouseButtonsSettings>(ctx, "mouseButtonShortcuts")
{
    private static readonly (string Key, string Label)[] Buttons =
    [
        ("Back", "Back button (side, rear)"), ("Forward", "Forward button (side, front)"), ("Middle", "Middle click"),
        ("TiltLeft", "Wheel tilt left"), ("TiltRight", "Wheel tilt right"),
    ];

    private readonly HashSet<string> _swallowedDown = new();
    private long _lastTilt;

    protected override void OnStart()
    {
        Snapshot();
        Track(Ctx.Mouse.Subscribe(OnMouse, priority: 50));
    }

    // Read on the hook thread, replaced (never mutated) from the UI thread.
    private volatile Dictionary<string, Services.Hotkey> _mappings = new();

    private void Snapshot()
    {
        var map = new Dictionary<string, Services.Hotkey>();
        foreach (var (button, combo) in Settings.Mappings)
            if (Services.Hotkey.TryParse(combo, out var hk)) map[button] = hk;
        _mappings = map;
    }

    private Services.Hotkey? MappingFor(string button) => _mappings.TryGetValue(button, out var hk) ? hk : null;

    // Hook thread.
    private bool OnMouse(MouseEvent e)
    {
        if (e.IsInjected) return false;
        string? button = e.Message switch
        {
            Native.WM_XBUTTONDOWN or Native.WM_XBUTTONUP => e.Data == 1 ? "Back" : "Forward",
            Native.WM_MBUTTONDOWN or Native.WM_MBUTTONUP => "Middle",
            Native.WM_MOUSEHWHEEL => e.Data < 0 ? "TiltLeft" : "TiltRight",
            _ => null,
        };
        if (button is null) return false;
        bool isUp = e.Message is Native.WM_XBUTTONUP or Native.WM_MBUTTONUP;
        lock (_swallowedDown)
        {
            if (isUp) return _swallowedDown.Remove(button); // swallow the release only if we took the press
        }
        if (MappingFor(button) is not { } hk || ExcludedAt(e.X, e.Y)) return false;

        if (e.Message == Native.WM_MOUSEHWHEEL)
        {
            var now = Environment.TickCount64;
            if (now - Interlocked.Read(ref _lastTilt) < 300) return true; // tilt repeats quickly: one action per push
            Interlocked.Exchange(ref _lastTilt, now);
        }
        else
        {
            lock (_swallowedDown) _swallowedDown.Add(button);
        }
        InputSender.Post(() => InputSender.Chord(hk));
        return true;
    }

    public override FrameworkElement CreateSettings()
    {
        var rows = Ui.Stack();
        foreach (var (key, label) in Buttons)
        {
            var box = new HotkeyBox(Settings.Mappings.GetValueOrDefault(key, ""), allowBareKeys: true);
            box.HotkeyChanged += s =>
            {
                if (s.Length == 0) Settings.Mappings.Remove(key); else Settings.Mappings[key] = s;
                SaveSettings();
                Snapshot();
            };
            rows.Children.Add(Ui.Row(label, box));
        }
        return Ui.Stack(
            Ui.Card(Ui.Stack(Ui.Muted("Click a box and press the keys to send. Leave empty to keep the button's normal behavior (Backspace clears)."), Ui.Spacer(), rows)),
            ExclusionEditor());
    }

    public override FrameworkElement CreateTile()
    {
        var mapped = Settings.Mappings.Where(m => m.Value.Length > 0).Select(m => $"{m.Key} → {m.Value}").ToList();
        return Ui.Muted(mapped.Count == 0 ? "No buttons mapped yet. Set them in Settings." : string.Join(" · ", mapped));
    }
}

public sealed class FocusFollowsMouseSettings
{
    public int DelayMs { get; set; } = 400;
    public bool RaiseWindow { get; set; } = true;
}

/// <summary>Uses Windows' own (hidden) "activate a window by hovering" option and restores the previous setting when turned off.</summary>
public sealed class FocusFollowsMouseModule(FeatureContext ctx) : FeatureModule<FocusFollowsMouseSettings>(ctx, "focusFollowsMouse")
{
    private (int Tracking, int ZOrder, int Timeout)? _previous;

    protected override void OnStart()
    {
        _previous = SavedProfileValues();
        Apply(true, Settings.RaiseWindow ? 1 : 0, Settings.DelayMs);
    }

    protected override void OnStop()
    {
        if (_previous is { } p) Apply(p.Tracking != 0, p.ZOrder, p.Timeout);
        _previous = null;
    }

    /// <summary>
    /// The user's real setting from their profile (we never write it there), so an earlier crash that left
    /// the live value on can't make "on" look like the user's choice.
    /// </summary>
    private static (int Tracking, int ZOrder, int Timeout) SavedProfileValues()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
        var mask = key?.GetValue("UserPreferencesMask") as byte[];
        int tracking = mask is { Length: > 0 } && (mask[0] & 0x01) != 0 ? 1 : 0;
        int zorder = mask is { Length: > 0 } && (mask[0] & 0x40) != 0 ? 1 : 0;
        int timeout = key?.GetValue("ActiveWndTrkTimeout") is int t ? t : 0;
        return (tracking, zorder, timeout);
    }

    /// <summary>Puts the live setting back to the user's own, in case an earlier run ended without cleaning up.</summary>
    public static void RestoreProfileValues()
    {
        var p = SavedProfileValues();
        Apply(p.Tracking != 0, p.ZOrder, p.Timeout);
    }

    // Not written to the user profile (no SPIF_UPDATEINIFILE), so a crash can't leave it on after sign-out.
    private static void Apply(bool tracking, int zorder, int timeoutMs)
    {
        Native.SystemParametersInfo(Native.SPI_SETACTIVEWNDTRKTIMEOUT, 0, new IntPtr(timeoutMs), Native.SPIF_SENDCHANGE);
        Native.SystemParametersInfo(Native.SPI_SETACTIVEWNDTRKZORDER, 0, new IntPtr(zorder), Native.SPIF_SENDCHANGE);
        Native.SystemParametersInfo(Native.SPI_SETACTIVEWINDOWTRACKING, 0, new IntPtr(tracking ? 1 : 0), Native.SPIF_SENDCHANGE);
    }

    private void Reapply() { SaveSettings(); if (IsRunning) Apply(true, Settings.RaiseWindow ? 1 : 0, Settings.DelayMs); }

    public override FrameworkElement CreateSettings() => Ui.Card(Ui.Stack(
        Ui.Row("Wait before focusing", Ui.Combo([0, 150, 400, 800, 1500], Settings.DelayMs, ms => ms == 0 ? "No delay" : $"{ms / 1000.0:0.##} s", ms => { Settings.DelayMs = ms; Reapply(); })),
        Ui.Toggle("Bring the focused window to the front", Settings.RaiseWindow, v => { Settings.RaiseWindow = v; Reapply(); })));

    public override FrameworkElement CreateTile() => Ui.Muted($"Hovering a window for {Settings.DelayMs / 1000.0:0.##} s focuses it.");
}
