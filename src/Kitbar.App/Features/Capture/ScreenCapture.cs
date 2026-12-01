// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kitbar.App.Interop;
using Kitbar.App.Services;

namespace Kitbar.App.Features.Capture;

/// <summary>Grabs screen pixels (physical coordinates; the app is per-monitor DPI aware).</summary>
public static class ScreenCapture
{
    public static Int32Rect VirtualScreen()
    {
        // SM_XVIRTUALSCREEN 76, SM_YVIRTUALSCREEN 77, SM_CXVIRTUALSCREEN 78, SM_CYVIRTUALSCREEN 79
        return new Int32Rect(GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));
    }

    /// <summary>Copies a screen rectangle into a frozen BGRA bitmap.</summary>
    public static BitmapSource Capture(int x, int y, int width, int height)
    {
        using var bmp = new System.Drawing.Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
            g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(width, height), System.Drawing.CopyPixelOperation.SourceCopy);
        var hbitmap = bmp.GetHbitmap();
        try
        {
            var source = Imaging.CreateBitmapSourceFromHBitmap(hbitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            // Normalize to 96 DPI so 1 image pixel = 1 DIP in editors; physical size is what matters for captures.
            var normalized = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[width * height * 4];
            normalized.CopyPixels(pixels, width * 4, 0);
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255; // GDI leaves alpha undefined
            var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            result.Freeze();
            return result;
        }
        finally { DeleteObject(hbitmap); }
    }

    public static BitmapSource Crop(BitmapSource source, int x, int y, int width, int height)
    {
        x = Math.Clamp(x, 0, source.PixelWidth - 1);
        y = Math.Clamp(y, 0, source.PixelHeight - 1);
        width = Math.Clamp(width, 1, source.PixelWidth - x);
        height = Math.Clamp(height, 1, source.PixelHeight - y);
        var stride = width * 4;
        var pixels = new byte[stride * height];
        source.CopyPixels(new Int32Rect(x, y, width, height), pixels, stride, 0);
        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }

    public static (byte R, byte G, byte B) PixelAt(BitmapSource source, int x, int y)
    {
        var px = new byte[4];
        source.CopyPixels(new Int32Rect(Math.Clamp(x, 0, source.PixelWidth - 1), Math.Clamp(y, 0, source.PixelHeight - 1), 1, 1), px, 4, 0);
        return (px[2], px[1], px[0]);
    }

    public static byte[] EncodePng(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    /// <summary>Visible top-level windows, front to back, with their visible bounds (for "click a window" capture).</summary>
    internal static List<(IntPtr Handle, Native.RECT Bounds)> WindowsFrontToBack()
    {
        var list = new List<(IntPtr, Native.RECT)>();
        var self = (uint)Environment.ProcessId;
        Native.EnumWindows((hwnd, _) =>
        {
            if (!Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd) || WindowInfo.IsCloaked(hwnd)) return true;
            Native.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == self) return true;
            var cls = WindowInfo.ClassName(hwnd);
            if (cls is "Progman" or "WorkerW") return true;
            var r = WindowInfo.VisibleBounds(hwnd);
            if (r.Width < 20 || r.Height < 20) return true;
            list.Add((hwnd, r));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
}
