// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows.Interop;

namespace Kitbar.App.Services;

/// <summary>A hidden message-only window that receives hotkey and clipboard messages.</summary>
public sealed class MessageWindow : IDisposable
{
    private readonly HwndSource _source;
    public event Action<int, IntPtr, IntPtr>? Message;

    public MessageWindow()
    {
        var p = new HwndSourceParameters("KitbarMessageWindow") { ParentWindow = new IntPtr(-3), WindowStyle = 0 };
        _source = new HwndSource(p);
        _source.AddHook(Hook);
    }

    public IntPtr Handle => _source.Handle;

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        try { Message?.Invoke(msg, wParam, lParam); }
        catch (Exception ex) { Log.Error($"Message 0x{msg:X} handler failed", ex); }
        return IntPtr.Zero;
    }

    public void Dispose() => _source.Dispose();
}
