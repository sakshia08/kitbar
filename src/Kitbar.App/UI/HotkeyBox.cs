// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows.Controls;
using System.Windows.Input;
using Kitbar.App.Services;

namespace Kitbar.App.UI;

/// <summary>Click it and press a shortcut. Backspace/Delete clears it.</summary>
public sealed class HotkeyBox : TextBox
{
    public event Action<string>? HotkeyChanged;

    public HotkeyBox(string value)
    {
        Text = value;
        IsReadOnly = true;
        MinWidth = 170;
        IsReadOnlyCaretVisible = false;
        ToolTip = "Click, then press the new shortcut. Backspace clears it.";
        PreviewKeyDown += OnKey;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.Tab or Key.Escape)
            return;
        if (key is Key.Back or Key.Delete)
        {
            Text = "";
            HotkeyChanged?.Invoke("");
            return;
        }
        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.None && key is not (>= Key.F1 and <= Key.F24)) return; // needs a modifier
        Text = new Hotkey(mods, key).ToString();
        HotkeyChanged?.Invoke(Text);
    }
}
