// SPDX-License-Identifier: GPL-3.0-or-later
using Kitbar.App.Interop;

namespace Kitbar.App.Services;

/// <summary>System-wide shortcuts via RegisterHotKey on the shared message window.</summary>
public sealed class HotkeyService
{
    private readonly MessageWindow _window;
    private readonly Dictionary<int, Action> _actions = new();
    private int _nextId = 1;

    public HotkeyService(MessageWindow window)
    {
        _window = window;
        _window.Message += (msg, wParam, _) =>
        {
            if (msg == Native.WM_HOTKEY && _actions.TryGetValue(wParam.ToInt32(), out var action))
                action();
        };
    }

    /// <returns>An id to unregister with, or null when the shortcut is invalid or taken by another app.</returns>
    public int? Register(string combo, Action action, string owner)
    {
        if (!Hotkey.TryParse(combo, out var hk))
        {
            if (!string.IsNullOrWhiteSpace(combo)) Log.Error($"{owner}: invalid shortcut '{combo}'");
            return null;
        }
        int id = _nextId++;
        if (!Native.RegisterHotKey(_window.Handle, id, hk.NativeModifiers | Native.MOD_NOREPEAT, hk.VirtualKey))
        {
            Log.Error($"{owner}: shortcut {hk} is already used by another app");
            return null;
        }
        _actions[id] = action;
        return id;
    }

    public void Unregister(int id)
    {
        if (_actions.Remove(id)) Native.UnregisterHotKey(_window.Handle, id);
    }
}
