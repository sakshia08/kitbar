// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using Kitbar.App.Interop;

namespace Kitbar.App.Services;

/// <summary>Synthesizes keyboard input. Our events carry <see cref="Signature"/> so our own hook can skip them.</summary>
public static class InputSender
{
    public static readonly IntPtr Signature = new(0x4B697462); // "Kitb"

    public const ushort VK_BACK = 0x08, VK_TAB = 0x09, VK_RETURN = 0x0D, VK_SHIFT = 0x10, VK_CONTROL = 0x11,
        VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_F4 = 0x73;

    private static readonly int[] Modifiers = [VK_SHIFT, VK_CONTROL, VK_MENU, VK_LWIN, VK_RWIN];

    private static readonly System.Collections.Concurrent.BlockingCollection<Action> Queue = StartQueue();

    private static System.Collections.Concurrent.BlockingCollection<Action> StartQueue()
    {
        var q = new System.Collections.Concurrent.BlockingCollection<Action>();
        new Thread(() =>
        {
            foreach (var a in q.GetConsumingEnumerable())
            {
                try { a(); } catch (Exception ex) { Log.Error("Queued input failed", ex); }
            }
        }) { IsBackground = true, Name = "Kitbar input sender" }.Start();
        return q;
    }

    /// <summary>Sends input later, in order, off the hook thread (hook callbacks must not inject synchronously).</summary>
    public static void Post(Action send) => Queue.Add(send);

    public static bool AnyModifierDown() => Modifiers.Any(vk => (Native.GetAsyncKeyState(vk) & 0x8000) != 0);

    /// <summary>Waits until the user lets go of the shortcut's modifier keys, so synthesized keys aren't combined with them.</summary>
    public static async Task WaitForModifiersReleasedAsync(int timeoutMs = 1500)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (AnyModifierDown() && Environment.TickCount64 < until)
            await Task.Delay(15);
    }

    public static void Chord(params ushort[] keys)
    {
        var inputs = new List<Native.INPUT>();
        foreach (var k in keys) inputs.Add(Key(k, up: false));
        foreach (var k in keys.Reverse()) inputs.Add(Key(k, up: true));
        Send(inputs);
    }

    /// <summary>Presses a shortcut such as Ctrl+Win+Left.</summary>
    public static void Chord(Hotkey hotkey)
    {
        var keys = new List<ushort>();
        var m = hotkey.Modifiers;
        if ((m & System.Windows.Input.ModifierKeys.Control) != 0) keys.Add(VK_CONTROL);
        if ((m & System.Windows.Input.ModifierKeys.Alt) != 0) keys.Add(VK_MENU);
        if ((m & System.Windows.Input.ModifierKeys.Shift) != 0) keys.Add(VK_SHIFT);
        if ((m & System.Windows.Input.ModifierKeys.Windows) != 0) keys.Add(VK_LWIN);
        keys.Add((ushort)hotkey.VirtualKey);
        Chord(keys.ToArray());
    }

    /// <summary>Synthesizes a wheel movement (120 = one notch). Positive horizontal = right.</summary>
    public static void Wheel(int delta, bool horizontal)
    {
        if (delta == 0) return;
        var input = new Native.INPUT
        {
            type = Native.INPUT_MOUSE,
            U = new Native.InputUnion
            {
                mi = new Native.MOUSEINPUT
                {
                    mouseData = unchecked((uint)delta),
                    dwFlags = horizontal ? Native.MOUSEEVENTF_HWHEEL : Native.MOUSEEVENTF_WHEEL,
                    dwExtraInfo = Signature,
                },
            },
        };
        Send([input]);
    }

    /// <summary>Re-sends a click of the middle (0) or X1/X2 (1, 2) button, e.g. after a press-and-hold check.</summary>
    public static void MouseClick(int button)
    {
        uint down = button == 0 ? 0x20u : 0x80u, up = button == 0 ? 0x40u : 0x100u;
        uint data = button switch { 1 => 1u, 2 => 2u, _ => 0u };
        Native.INPUT Make(uint flags) => new()
        {
            type = Native.INPUT_MOUSE,
            U = new Native.InputUnion { mi = new Native.MOUSEINPUT { dwFlags = flags, mouseData = data, dwExtraInfo = Signature } },
        };
        Send([Make(down), Make(up)]);
    }

    public static void Backspaces(int count)
    {
        var inputs = new List<Native.INPUT>();
        for (int i = 0; i < count; i++) { inputs.Add(Key(VK_BACK, false)); inputs.Add(Key(VK_BACK, true)); }
        Send(inputs);
    }

    public static void Text(string text)
    {
        var inputs = new List<Native.INPUT>();
        foreach (var ch in text.Replace("\r\n", "\n"))
        {
            if (ch == '\n') { inputs.Add(Key(VK_RETURN, false)); inputs.Add(Key(VK_RETURN, true)); continue; }
            if (ch == '\t') { inputs.Add(Key(VK_TAB, false)); inputs.Add(Key(VK_TAB, true)); continue; }
            inputs.Add(Unicode(ch, false));
            inputs.Add(Unicode(ch, true));
        }
        Send(inputs);
    }

    private static readonly HashSet<ushort> Extended = [0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, VK_LWIN, VK_RWIN, 0x5D, 0x6F, 0x90];

    private static Native.INPUT Key(ushort vk, bool up) => new()
    {
        type = Native.INPUT_KEYBOARD,
        U = new Native.InputUnion
        {
            ki = new Native.KEYBDINPUT
            {
                wVk = vk,
                dwFlags = (up ? Native.KEYEVENTF_KEYUP : 0) | (Extended.Contains(vk) ? Native.KEYEVENTF_EXTENDEDKEY : 0),
                dwExtraInfo = Signature,
            },
        },
    };

    private static Native.INPUT Unicode(char ch, bool up) => new()
    {
        type = Native.INPUT_KEYBOARD,
        U = new Native.InputUnion
        {
            ki = new Native.KEYBDINPUT { wScan = ch, dwFlags = Native.KEYEVENTF_UNICODE | (up ? Native.KEYEVENTF_KEYUP : 0), dwExtraInfo = Signature },
        },
    };

    private static void Send(List<Native.INPUT> inputs)
    {
        if (inputs.Count == 0) return;
        var sent = Native.SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<Native.INPUT>());
        if (sent != inputs.Count) Log.Error($"SendInput sent {sent}/{inputs.Count} (blocked by an elevated window?)");
    }
}
