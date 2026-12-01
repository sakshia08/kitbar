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

/// <summary>
/// One shared low-level keyboard hook. It is installed only while at least one
/// feature listens, so installing no keyboard features costs nothing.
/// Handlers run on the UI thread and must be fast; return true to swallow the key.
/// </summary>
public sealed class KeyboardHook : IDisposable
{
    private readonly List<Func<KeyEvent, bool>> _handlers = new();
    private readonly Native.LowLevelProc _proc;
    private IntPtr _hook;

    public KeyboardHook() => _proc = Callback;

    public IDisposable Subscribe(Func<KeyEvent, bool> handler)
    {
        _handlers.Add(handler);
        EnsureHook();
        return new Unsubscriber(() =>
        {
            _handlers.Remove(handler);
            if (_handlers.Count == 0) RemoveHook();
        });
    }

    private void EnsureHook()
    {
        if (_hook != IntPtr.Zero) return;
        _hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _proc, Native.GetModuleHandleW(null), 0);
        if (_hook == IntPtr.Zero) Log.Error("Keyboard hook failed: " + Marshal.GetLastWin32Error());
        else Log.Info("Keyboard hook installed");
    }

    private void RemoveHook()
    {
        if (_hook == IntPtr.Zero) return;
        Native.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        Log.Info("Keyboard hook removed");
    }

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var data = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            int msg = wParam.ToInt32();
            var e = new KeyEvent
            {
                VirtualKey = data.vkCode,
                ScanCode = data.scanCode,
                IsDown = msg is Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN,
                IsInjected = (data.flags & Native.LLKHF_INJECTED) != 0,
                IsOurs = data.dwExtraInfo == InputSender.Signature,
            };
            bool swallow = false;
            foreach (var h in _handlers.ToArray())
            {
                try { swallow |= h(e); }
                catch (Exception ex) { Log.Error("Keyboard handler failed", ex); }
            }
            if (swallow) return new IntPtr(1);
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose() => RemoveHook();

    private sealed class Unsubscriber(Action action) : IDisposable
    {
        private Action? _action = action;
        public void Dispose() { _action?.Invoke(); _action = null; }
    }
}
