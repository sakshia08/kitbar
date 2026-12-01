// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using Kitbar.App.Interop;

namespace Kitbar.App.Services;

public sealed class KeyEvent
{
    public uint VirtualKey { get; init; }
    public uint ScanCode { get; init; }
    public bool IsDown { get; init; }
    public bool IsInjected { get; init; }
    public bool IsOurs { get; init; }
}

public sealed class MouseEvent
{
    public int Message { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    /// <summary>Wheel delta (signed) for wheel messages; X button number (1 or 2) for X button messages.</summary>
    public int Data { get; init; }
    public bool IsInjected { get; init; }
    public bool IsOurs { get; init; }
}

/// <summary>
/// One low-level hook of a kind, installed on the <see cref="InputHookThread"/> only while someone listens.
/// Handlers run on the hook thread (never the UI thread), must be fast and must dispatch any UI work.
/// The first handler that returns true swallows the event; later handlers don't see it.
/// </summary>
public abstract class LowLevelHook<TEvent> : IDisposable
{
    private readonly InputHookThread _thread;
    private readonly int _kind;
    private readonly Native.LowLevelProc _proc;
    private volatile Func<TEvent, bool>[] _handlers = [];
    private readonly List<(Func<TEvent, bool> Handler, int Priority)> _registrations = new();
    private readonly object _gate = new();
    private IntPtr _hook;

    protected LowLevelHook(InputHookThread thread, int kind)
    {
        _thread = thread;
        _kind = kind;
        _proc = Callback;
    }

    protected abstract string Name { get; }
    protected abstract TEvent? Read(IntPtr wParam, IntPtr lParam);

    /// <param name="priority">Higher runs first. Order must not depend on which feature was installed first.</param>
    public IDisposable Subscribe(Func<TEvent, bool> handler, int priority = 0)
    {
        lock (_gate)
        {
            _registrations.Add((handler, priority));
            Publish();
            if (_registrations.Count == 1)
            {
                try { _thread.Invoke(Install); }
                catch { _registrations.RemoveAll(r => r.Handler == handler); Publish(); throw; }
            }
        }
        return new Unsubscriber(() =>
        {
            lock (_gate)
            {
                _registrations.RemoveAll(r => r.Handler == handler);
                Publish();
                if (_registrations.Count == 0)
                {
                    try { _thread.Invoke(Remove); } catch (TimeoutException ex) { Log.Error($"{Name} hook removal timed out", ex); }
                }
            }
        });
    }

    private void Publish() =>
        _handlers = _registrations.Select((r, i) => (r, i)).OrderByDescending(x => x.r.Priority).ThenBy(x => x.i).Select(x => x.r.Handler).ToArray();

    private void Install()
    {
        if (_hook != IntPtr.Zero) return;
        _hook = Native.SetWindowsHookEx(_kind, _proc, Native.GetModuleHandleW(null), 0);
        if (_hook == IntPtr.Zero) Log.Error($"{Name} hook failed: {Marshal.GetLastWin32Error()}");
        else Log.Info($"{Name} hook installed");
    }

    private void Remove()
    {
        if (_hook == IntPtr.Zero) return;
        Native.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        Log.Info($"{Name} hook removed");
    }

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && Read(wParam, lParam) is { } e)
        {
            foreach (var h in _handlers)
            {
                bool swallow;
                try { swallow = h(e); }
                catch (Exception ex) { Log.Error($"{Name} handler failed", ex); swallow = false; }
                if (swallow) return new IntPtr(1);
            }
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        lock (_gate) { _registrations.Clear(); _handlers = []; }
        try { _thread.Invoke(Remove); } catch (Exception ex) { Log.Error($"{Name} hook removal failed", ex); }
    }

    private sealed class Unsubscriber(Action action) : IDisposable
    {
        private Action? _action = action;
        public void Dispose() { Interlocked.Exchange(ref _action, null)?.Invoke(); }
    }
}

public sealed class KeyboardHook(InputHookThread thread) : LowLevelHook<KeyEvent>(thread, Native.WH_KEYBOARD_LL)
{
    protected override string Name => "Keyboard";

    protected override KeyEvent Read(IntPtr wParam, IntPtr lParam)
    {
        var d = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
        int msg = wParam.ToInt32();
        return new KeyEvent
        {
            VirtualKey = d.vkCode,
            ScanCode = d.scanCode,
            IsDown = msg is Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN,
            IsInjected = (d.flags & Native.LLKHF_INJECTED) != 0,
            IsOurs = d.dwExtraInfo == InputSender.Signature,
        };
    }
}

public sealed class MouseHook(InputHookThread thread) : LowLevelHook<MouseEvent>(thread, Native.WH_MOUSE_LL)
{
    protected override string Name => "Mouse";

    protected override MouseEvent Read(IntPtr wParam, IntPtr lParam)
    {
        var d = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
        int msg = wParam.ToInt32();
        int data = msg switch
        {
            Native.WM_MOUSEWHEEL or Native.WM_MOUSEHWHEEL => (short)(d.mouseData >> 16),
            Native.WM_XBUTTONDOWN or Native.WM_XBUTTONUP => (int)(d.mouseData >> 16),
            _ => 0,
        };
        return new MouseEvent
        {
            Message = msg, X = d.pt.X, Y = d.pt.Y, Data = data,
            IsInjected = (d.flags & Native.LLMHF_INJECTED) != 0,
            IsOurs = d.dwExtraInfo == InputSender.Signature,
        };
    }
}
