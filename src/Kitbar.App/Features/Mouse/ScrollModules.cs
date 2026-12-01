// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Kitbar.App.UI;

namespace Kitbar.App.Features.Mouse;

public sealed class ScrollHorizontalSettings
{
    /// <summary>"Shift", "Ctrl+Shift" or "Alt+Shift".</summary>
    public string Modifier { get; set; } = "Shift";
}

/// <summary>Hold a key and the vertical wheel scrolls sideways, in every app (not just the ones that support Shift+wheel).</summary>
public sealed class ScrollHorizontalModule(FeatureContext ctx) : MouseFeature<ScrollHorizontalSettings>(ctx, "scrollHorizontal")
{
    protected override void OnStart() => Track(Ctx.Mouse.Subscribe(OnMouse, priority: 40));

    private bool ModifierHeld()
    {
        bool shift = KeyboardText.IsDown(0x10), ctrl = KeyboardText.IsDown(0x11), alt = KeyboardText.IsDown(0x12);
        return Settings.Modifier switch
        {
            "Ctrl+Shift" => shift && ctrl && !alt,
            "Alt+Shift" => shift && alt && !ctrl,
            _ => shift && !ctrl && !alt,
        };
    }

    private bool OnMouse(MouseEvent e)
    {
        if (e.Message != Native.WM_MOUSEWHEEL || e.IsInjected || !ModifierHeld() || ExcludedAt(e.X, e.Y)) return false;
        int delta = -e.Data; // wheel down (negative) scrolls right
        InputSender.Post(() => InputSender.Wheel(delta, horizontal: true));
        return true;
    }

    public override FrameworkElement CreateSettings() => Ui.Stack(
        Ui.Card(Ui.Row("Hold", Ui.Combo(["Shift", "Ctrl+Shift", "Alt+Shift"], Settings.Modifier, s => s, s => { Settings.Modifier = s; SaveSettings(); }),
            "While held, the wheel scrolls left/right")),
        ExclusionEditor());

    public override FrameworkElement CreateTile() => Ui.Muted($"Hold {Settings.Modifier} and use the wheel to scroll sideways.");
}

public sealed class SmoothScrollSettings
{
    public int DurationMs { get; set; } = 260;
    public double Speed { get; set; } = 1.0;
}

/// <summary>Turns each wheel notch into a short eased glide. Touchpads (already smooth) are left alone.</summary>
public sealed class SmoothScrollModule(FeatureContext ctx) : MouseFeature<SmoothScrollSettings>(ctx, "smoothScroll")
{
    private SmoothScroller? _scroller;

    protected override void OnStart()
    {
        _scroller = new SmoothScroller(() => Settings.DurationMs);
        Track(Ctx.Mouse.Subscribe(OnMouse, priority: 0)); // last: other mouse features get first pick
    }

    protected override void OnStop()
    {
        _scroller?.Dispose();
        _scroller = null;
    }

    private bool OnMouse(MouseEvent e)
    {
        if (e.Message is not (Native.WM_MOUSEWHEEL or Native.WM_MOUSEHWHEEL) || e.IsInjected) return false;
        if (e.Data == 0 || e.Data % 120 != 0) return false; // high-resolution devices are already smooth
        if (KeyboardText.IsDown(0x11)) return false;          // Ctrl+wheel is zoom: keep it crisp
        if (ExcludedAt(e.X, e.Y)) return false;
        _scroller?.Add(e.Data * Settings.Speed, e.Message == Native.WM_MOUSEHWHEEL);
        return true;
    }

    public override FrameworkElement CreateSettings() => Ui.Stack(
        Ui.Card(Ui.Stack(
            Ui.Row("Glide", Ui.Combo([150, 260, 400, 600], Settings.DurationMs, ms => ms switch { 150 => "Short", 260 => "Normal", 400 => "Long", _ => "Very long" },
                ms => { Settings.DurationMs = ms; SaveSettings(); })),
            Ui.Row("Distance per notch", Ui.Combo([0.75, 1.0, 1.5, 2.0, 3.0], Settings.Speed, s => $"{s:0.##}×", s => { Settings.Speed = s; SaveSettings(); })),
            Ui.Muted("Ctrl+wheel (zoom) and precision touchpads are not changed."))),
        ExclusionEditor());

    public override FrameworkElement CreateTile() => Ui.Muted("Mouse wheel scrolling glides smoothly.");
}

/// <summary>Emits many small wheel events with exponential easing on its own thread.</summary>
internal sealed class SmoothScroller : IDisposable
{
    private readonly Func<int> _durationMs;
    private readonly AutoResetEvent _signal = new(false);
    private readonly object _gate = new();
    private readonly Thread _thread;
    private double _pendingV, _pendingH;
    private volatile bool _disposed;

    public SmoothScroller(Func<int> durationMs)
    {
        _durationMs = durationMs;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Kitbar smooth scroll", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Add(double delta, bool horizontal)
    {
        lock (_gate)
        {
            ref double p = ref horizontal ? ref _pendingH : ref _pendingV;
            p = Math.Sign(p) == -Math.Sign(delta) ? delta : p + delta; // reversing direction cancels the rest
        }
        _signal.Set();
    }

    private void Loop()
    {
        while (!_disposed)
        {
            _signal.WaitOne();
            if (_disposed) return;
            TimeBeginPeriod(1);
            try { Animate(); }
            catch (Exception ex) { Log.Error("Smooth scroll failed", ex); }
            finally { TimeEndPeriod(1); }
        }
    }

    private void Animate()
    {
        var clock = Stopwatch.StartNew();
        double last = 0, carryV = 0, carryH = 0;
        while (!_disposed)
        {
            Thread.Sleep(7);
            double now = clock.Elapsed.TotalMilliseconds, dt = now - last;
            last = now;
            double tau = Math.Max(30, _durationMs() / 3.0);
            double fraction = 1 - Math.Exp(-dt / tau);
            int sendV, sendH;
            lock (_gate)
            {
                sendV = Step(ref _pendingV, ref carryV, fraction);
                sendH = Step(ref _pendingH, ref carryH, fraction);
                if (sendV == 0 && sendH == 0 && Math.Abs(_pendingV) < 1 && Math.Abs(_pendingH) < 1)
                {
                    _pendingV = _pendingH = 0;
                    return;
                }
            }
            if (sendV != 0) InputSender.Wheel(sendV, horizontal: false);
            if (sendH != 0) InputSender.Wheel(sendH, horizontal: true);
        }
    }

    private static int Step(ref double pending, ref double carry, double fraction)
    {
        if (Math.Abs(pending) < 1) { pending = 0; return 0; }
        double amount = Math.Abs(pending) < 4 ? pending : pending * fraction;
        pending -= amount;
        carry += amount;
        int whole = (int)Math.Truncate(carry);
        carry -= whole;
        return whole;
    }

    public void Dispose()
    {
        _disposed = true;
        _signal.Set();
    }

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")] private static extern uint TimeBeginPeriod(uint ms);
    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")] private static extern uint TimeEndPeriod(uint ms);
}
