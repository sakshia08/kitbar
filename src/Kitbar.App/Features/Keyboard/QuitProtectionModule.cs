// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Kitbar.App.UI;

namespace Kitbar.App.Features.KeyboardTools;

public sealed class QuitProtectionSettings
{
    public bool ProtectAltF4 { get; set; } = true;
    public bool ProtectCtrlQ { get; set; } = true;
    public int HoldMilliseconds { get; set; } = 700;
    /// <summary>Process names (without .exe) that are left alone, comma separated.</summary>
    public string ExcludedApps { get; set; } = "";
}

/// <summary>Alt+F4 and Ctrl+Q only act when held, so a stray press can't close an app.</summary>
public sealed class QuitProtectionModule(FeatureContext ctx) : FeatureModule<QuitProtectionSettings>(ctx, "quitProtection")
{
    private const uint VK_F4 = 0x73, VK_Q = 0x51, MaskKey = 0xE8; // 0xE8 is unassigned: used to stop a lone Alt from opening menus

    private readonly DispatcherTimer _timer = new();
    private volatile int _heldKey;   // the key currently held for confirmation (0 = none); written on the hook thread
    private bool _fired;              // UI thread only
    private IntPtr _target;

    protected override void OnStart()
    {
        _timer.Tick += OnHoldComplete;
        Track(() => _timer.Tick -= OnHoldComplete);
        Track(Ctx.Keyboard.Subscribe(OnKey));
    }

    protected override void OnStop() { _timer.Stop(); _heldKey = 0; }

    // Runs on the hook thread: decide quickly, hand timers and UI to the dispatcher.
    private bool OnKey(KeyEvent e)
    {
        if (e.IsInjected) return false;

        if (_heldKey == (int)e.VirtualKey)
        {
            if (!e.IsDown) { _heldKey = 0; Ctx.Dispatcher.BeginInvoke(() => { _timer.Stop(); _fired = false; }); }
            return true; // swallow repeats and the release
        }
        if (!e.IsDown) return false;

        bool alt = KeyboardText.IsDown(0x12), ctrl = KeyboardText.IsDown(0x11), shift = KeyboardText.IsDown(0x10);
        bool altF4 = Settings.ProtectAltF4 && e.VirtualKey == VK_F4 && alt && !ctrl && !shift;
        bool ctrlQ = Settings.ProtectCtrlQ && e.VirtualKey == VK_Q && ctrl && !alt && !shift;
        if (!altF4 && !ctrlQ) return false;
        if (IsExcluded()) return false;

        _heldKey = (int)e.VirtualKey;
        var target = Native.GetForegroundWindow();
        int hold = Math.Clamp(Settings.HoldMilliseconds, 200, 3000);
        Ctx.Dispatcher.BeginInvoke(() =>
        {
            _fired = false;
            _target = target;
            if (altF4) InputSender.Chord((ushort)MaskKey);
            _timer.Interval = TimeSpan.FromMilliseconds(hold);
            _timer.Stop();
            _timer.Start();
            Osd.Show(altF4 ? "Keep holding Alt+F4 to close" : "Keep holding Ctrl+Q to quit", hold / 1000.0 + 0.4);
        });
        return true;
    }

    private void OnHoldComplete(object? sender, EventArgs e)
    {
        _timer.Stop();
        int key = _heldKey;
        if (key == 0 || _fired) return;
        _fired = true;
        if (key == (int)VK_F4)
        {
            Native.PostMessageW(_target, Native.WM_SYSCOMMAND, new IntPtr(Native.SC_CLOSE), IntPtr.Zero);
        }
        else if (KeyboardText.IsDown(0x11))
        {
            InputSender.Chord((ushort)VK_Q); // Ctrl is still physically held, so the app receives Ctrl+Q
        }
    }

    private bool IsExcluded()
    {
        var name = KeyboardText.ForegroundProcessName();
        return name is not null && Settings.ExcludedApps
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(x => x.Replace(".exe", "", StringComparison.OrdinalIgnoreCase).Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    public override FrameworkElement CreateSettings()
    {
        var excluded = new TextBox { Text = Settings.ExcludedApps, MinWidth = 260 };
        excluded.LostFocus += (_, _) => { Settings.ExcludedApps = excluded.Text; SaveSettings(); };
        return Ui.Card(Ui.Stack(
            Ui.Toggle("Protect Alt+F4 (close window)", Settings.ProtectAltF4, v => { Settings.ProtectAltF4 = v; SaveSettings(); }),
            Ui.Toggle("Protect Ctrl+Q (quit app)", Settings.ProtectCtrlQ, v => { Settings.ProtectCtrlQ = v; SaveSettings(); }),
            Ui.Row("Hold for", Ui.Combo([400, 700, 1000, 1500], Settings.HoldMilliseconds, ms => $"{ms / 1000.0:0.#} s", ms => { Settings.HoldMilliseconds = ms; SaveSettings(); })),
            Ui.Row("Leave these apps alone", excluded, "Process names, comma separated (e.g. code, notepad)"),
            Ui.Muted("Doesn't apply to apps running as administrator unless this app runs as administrator too.")));
    }

    public override FrameworkElement CreateTile() =>
        Ui.Muted($"Hold Alt+F4{(Settings.ProtectCtrlQ ? " or Ctrl+Q" : "")} for {Settings.HoldMilliseconds / 1000.0:0.#} s to close.");
}
