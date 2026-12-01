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

    private static Native.INPUT Key(ushort vk, bool up) => new()
    {
        type = Native.INPUT_KEYBOARD,
        U = new Native.InputUnion { ki = new Native.KEYBDINPUT { wVk = vk, dwFlags = up ? Native.KEYEVENTF_KEYUP : 0, dwExtraInfo = Signature } },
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
