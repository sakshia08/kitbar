// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kitbar.App.Interop;

namespace Kitbar.App.Features.Island.Watch;

/// <summary>A captured area: BGRA pixels plus a frozen bitmap of them (safe to hand to the UI thread).</summary>
internal sealed record WatchFrame(BitmapSource Image, byte[] Pixels, int Width, int Height);

internal enum GrabStatus { Ok, Gone, Minimized, Failed }

/// <summary>
/// Captures part of a window with PrintWindow(PW_RENDERFULLCONTENT), so it keeps working while the window is covered;
/// falls back to the screen pixels when the window renders nothing. GDI only, safe on any thread.
/// </summary>
internal static class WindowGrabber
{
    private const uint PW_RENDERFULLCONTENT = 2;
    private const uint SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;

    public static bool IsAlive(IntPtr hwnd) => IsWindow(hwnd);

    /// <param name="area">The area relative to the window rectangle (GetWindowRect), in physical pixels.</param>
    /// <param name="scale">Window-bitmap pixels per physical pixel (≠ 1 for DPI-virtualized windows).</param>
    /// <param name="screenOnly">Skip PrintWindow and copy the screen pixels at the window's current position.</param>
    public static (GrabStatus Status, WatchFrame? Frame) Grab(IntPtr hwnd, Int32Rect area, double scale, bool screenOnly)
    {
        if (!IsWindow(hwnd)) return (GrabStatus.Gone, null);
        if (Native.IsIconic(hwnd)) return (GrabStatus.Minimized, null);
        if (!Native.GetWindowRect(hwnd, out var wr) || wr.Width <= 0 || wr.Height <= 0) return (GrabStatus.Failed, null);

        // Keep the area inside the window (it may have been resized).
        int ax = Math.Clamp(area.X, 0, wr.Width - 1), ay = Math.Clamp(area.Y, 0, wr.Height - 1);
        int aw = Math.Min(area.Width, wr.Width - ax), ah = Math.Min(area.Height, wr.Height - ay);
        if (aw < 2 || ah < 2) return (GrabStatus.Failed, null);

        IntPtr screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return (GrabStatus.Failed, null);
        try
        {
            byte[]? pixels = null;
            int outW = aw, outH = ah;
            if (!screenOnly)
            {
                int bw = Math.Max(1, (int)Math.Ceiling(wr.Width * scale)), bh = Math.Max(1, (int)Math.Ceiling(wr.Height * scale));
                int sx = (int)Math.Round(ax * scale), sy = (int)Math.Round(ay * scale);
                int sw = Math.Max(1, Math.Min((int)Math.Round(aw * scale), bw - sx)), sh = Math.Max(1, Math.Min((int)Math.Round(ah * scale), bh - sy));
                pixels = PrintArea(hwnd, screen, bw, bh, sx, sy, sw, sh);
                if (pixels is not null && !AllBlack(pixels)) { outW = sw; outH = sh; }
                else pixels = null;
            }
            pixels ??= Copy(screen, wr.Left + ax, wr.Top + ay, aw, ah, screen: true);
            if (pixels is null) return (GrabStatus.Failed, null);
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255; // GDI leaves alpha undefined
            var image = BitmapSource.Create(outW, outH, 96, 96, PixelFormats.Bgra32, null, pixels, outW * 4);
            image.Freeze();
            return (GrabStatus.Ok, new WatchFrame(image, pixels, outW, outH));
        }
        finally { ReleaseDC(IntPtr.Zero, screen); }
    }

    /// <summary>PrintWindow into a window-sized bitmap, then copy out the area.</summary>
    private static byte[]? PrintArea(IntPtr hwnd, IntPtr screen, int bw, int bh, int sx, int sy, int sw, int sh)
    {
        IntPtr dc = CreateCompatibleDC(screen);
        IntPtr bmp = CreateCompatibleBitmap(screen, bw, bh);
        if (dc == IntPtr.Zero || bmp == IntPtr.Zero)
        {
            if (bmp != IntPtr.Zero) DeleteObject(bmp);
            if (dc != IntPtr.Zero) DeleteDC(dc);
            return null;
        }
        IntPtr old = SelectObject(dc, bmp);
        try
        {
            if (!PrintWindow(hwnd, dc, PW_RENDERFULLCONTENT)) return null;
            return Copy(dc, sx, sy, sw, sh, screen: false);
        }
        finally
        {
            SelectObject(dc, old);
            DeleteObject(bmp);
            DeleteDC(dc);
        }
    }

    /// <summary>BitBlt a rectangle of <paramref name="source"/> into a top-down 32-bit DIB and return its bytes.</summary>
    private static byte[]? Copy(IntPtr source, int x, int y, int w, int h, bool screen)
    {
        var header = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32, biCompression = 0,
        };
        IntPtr dc = CreateCompatibleDC(source);
        if (dc == IntPtr.Zero) return null;
        IntPtr dib = CreateDIBSection(dc, ref header, 0, out var bits, IntPtr.Zero, 0);
        if (dib == IntPtr.Zero) { DeleteDC(dc); return null; }
        IntPtr old = SelectObject(dc, dib);
        try
        {
            if (!BitBlt(dc, 0, 0, w, h, source, x, y, SRCCOPY | (screen ? CAPTUREBLT : 0))) return null;
            GdiFlush();
            var pixels = new byte[w * h * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            return pixels;
        }
        finally
        {
            SelectObject(dc, old);
            DeleteObject(dib);
            DeleteDC(dc);
        }
    }

    private static bool AllBlack(byte[] bgra)
    {
        for (int i = 0; i < bgra.Length; i += 4)
            if (bgra[i] != 0 || bgra[i + 1] != 0 || bgra[i + 2] != 0) return false;
        return true;
    }

    /// <summary>Monitor DPI ÷ window DPI: 1 for DPI-aware windows, &gt; 1 for bitmap-stretched (DPI-unaware) ones on a scaled display.</summary>
    public static double VirtualizationScale(IntPtr hwnd)
    {
        try
        {
            uint windowDpi = GetDpiForWindow(hwnd);
            var monitor = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
            if (windowDpi == 0 || GetDpiForMonitor(monitor, 0, out var mx, out _) != 0 || mx == 0) return 1;
            return mx / (double)windowDpi;
        }
        catch (Exception) { return 1; }
    }

    /// <summary>16×16 grid of average luminance, for comparing captures of different sizes.</summary>
    public static double[] Signature(byte[] bgra, int w, int h)
    {
        const int n = 16;
        var sums = new double[n * n];
        var counts = new int[n * n];
        for (int y = 0; y < h; y++)
        {
            int cy = y * n / h;
            int row = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                int i = row + x * 4;
                int c = cy * n + x * n / w;
                sums[c] += 0.114 * bgra[i] + 0.587 * bgra[i + 1] + 0.299 * bgra[i + 2];
                counts[c]++;
            }
        }
        for (int i = 0; i < sums.Length; i++) sums[i] = counts[i] == 0 ? 0 : sums[i] / counts[i];
        return sums;
    }

    public static double SignatureDistance(double[] a, double[] b)
    {
        double d = 0;
        for (int i = 0; i < a.Length; i++) d += Math.Abs(a[i] - b[i]);
        return d / a.Length;
    }

    public static (byte[] Pixels, int Width, int Height) Bgra(BitmapSource image)
    {
        var src = image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        int w = src.PixelWidth, h = src.PixelHeight;
        var pixels = new byte[w * h * 4];
        src.CopyPixels(pixels, w * 4, 0);
        return (pixels, w, h);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER header, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dest, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
}

/// <summary>
/// "When it changes": mean absolute pixel difference against the recent frames, ignoring tiny noise
/// and 8×8 cells that flicker back and forth (blinking cursors, spinners).
/// </summary>
internal sealed class ChangeDetector
{
    private const int Cell = 8, PixelNoise = 16, History = 5;
    private readonly List<byte[]> _frames = new();
    private int _w, _h, _cols, _rows;
    private bool[] _flicker = [];

    public void Reset() { _frames.Clear(); _w = _h = 0; }

    /// <summary>Adds a frame; true when it differs from every recent frame by more than <paramref name="threshold"/> (0–255 scale).</summary>
    public bool Push(WatchFrame f, double threshold)
    {
        if (f.Width != _w || f.Height != _h)
        {
            _frames.Clear();
            _w = f.Width; _h = f.Height;
            _cols = (_w + Cell - 1) / Cell; _rows = (_h + Cell - 1) / Cell;
            _flicker = new bool[_cols * _rows];
        }
        bool changed = false;
        if (_frames.Count >= 1)
        {
            var vsLast = CellDiffs(f.Pixels, _frames[^1]);
            if (_frames.Count >= 2)
            {
                // A cell that changed since the last frame but matches the one before it is flickering: ignore it from now on.
                var vsBefore = CellDiffs(f.Pixels, _frames[^2]);
                for (int c = 0; c < vsLast.Length; c++)
                    if (vsLast[c] > 0 && vsBefore[c] == 0) _flicker[c] = true;
            }
            changed = _frames.Count >= 2 && Score(vsLast) > threshold
                && _frames.Take(_frames.Count - 1).All(old => Score(CellDiffs(f.Pixels, old)) > threshold);
        }
        _frames.Add(f.Pixels);
        if (_frames.Count > History) _frames.RemoveAt(0);
        return changed;
    }

    private double Score(double[] cells)
    {
        double sum = 0;
        for (int c = 0; c < cells.Length; c++) if (!_flicker[c]) sum += cells[c];
        return sum / ((double)_w * _h);
    }

    private double[] CellDiffs(byte[] a, byte[] b)
    {
        var cells = new double[_cols * _rows];
        for (int y = 0; y < _h; y++)
        {
            int row = y * _w * 4, cellRow = y / Cell * _cols;
            for (int x = 0; x < _w; x++)
            {
                int i = row + x * 4;
                int d = (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2])) / 3;
                if (d >= PixelNoise) cells[cellRow + x / Cell] += d;
            }
        }
        return cells;
    }
}
