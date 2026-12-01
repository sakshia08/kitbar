// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Interop;
using Kitbar.App.Interop;
using Kitbar.App.Services;

namespace Kitbar.App.UI;

/// <summary>Places a shown window next to the pointer on whichever display the pointer is on (mixed DPI safe).</summary>
public static class Placement
{
    public static void NearCursor(Window window, int offsetX = 24, int offsetY = 24)
    {
        Native.GetCursorPos(out var p);
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        // Move onto the pointer's display first so Windows applies that display's DPI, then size-correct.
        Native.SetWindowPos(hwnd, IntPtr.Zero, p.X + offsetX, p.Y + offsetY, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            Native.GetWindowRect(hwnd, out var r);
            var wa = WindowInfo.Info(Native.MonitorFromPoint(p, Native.MONITOR_DEFAULTTONEAREST)).rcWork;
            int x = p.X + offsetX, y = p.Y + offsetY;
            if (x + r.Width > wa.Right) x = p.X - offsetX - r.Width;
            if (y + r.Height > wa.Bottom) y = wa.Bottom - r.Height;
            x = Math.Clamp(x, wa.Left, Math.Max(wa.Left, wa.Right - r.Width));
            y = Math.Clamp(y, wa.Top, Math.Max(wa.Top, wa.Bottom - r.Height));
            Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        });
    }
}
