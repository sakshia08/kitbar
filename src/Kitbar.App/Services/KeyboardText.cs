// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Text;
using Kitbar.App.Interop;

namespace Kitbar.App.Services;

/// <summary>Turns a low-level key event into the character it types in the foreground app's keyboard layout.</summary>
public static class KeyboardText
{
    private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_CAPITAL = 0x14, VK_LWIN = 0x5B, VK_RWIN = 0x5C,
        VK_LCONTROL = 0xA2, VK_RMENU = 0xA5;
    private const uint DontChangeState = 0x4;

    public static bool IsDown(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>True for AltGr (Right Alt, which Windows reports as Ctrl+Alt).</summary>
    public static bool IsAltGr => IsDown(VK_RMENU) && IsDown(VK_LCONTROL);

    /// <summary>Ctrl, Alt or Win is held for a shortcut (AltGr doesn't count).</summary>
    public static bool ShortcutModifierDown =>
        IsDown(VK_LWIN) || IsDown(VK_RWIN) || ((IsDown(VK_CONTROL) || IsDown(VK_MENU)) && !IsAltGr);

    public static char? ToChar(KeyEvent e)
    {
        var state = new byte[256];
        if (IsDown(VK_SHIFT)) state[VK_SHIFT] = 0x80;
        if ((Native.GetKeyState(VK_CAPITAL) & 1) != 0) state[VK_CAPITAL] = 0x01;
        if (IsAltGr) { state[VK_CONTROL] = 0x80; state[VK_MENU] = 0x80; }
        var fg = Native.GetForegroundWindow();
        var layout = Native.GetKeyboardLayout(Native.GetWindowThreadProcessId(fg, out _));
        var sb = new StringBuilder(4);
        int n = Native.ToUnicodeEx(e.VirtualKey, e.ScanCode, state, sb, sb.Capacity, DontChangeState, layout);
        return n == 1 && !char.IsControl(sb[0]) ? sb[0] : null;
    }

    public static uint ForegroundProcessId()
    {
        Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out var pid);
        return pid;
    }

    public static string? ForegroundProcessName()
    {
        try { return Process.GetProcessById((int)ForegroundProcessId()).ProcessName; }
        catch (ArgumentException) { return null; }
    }
}
