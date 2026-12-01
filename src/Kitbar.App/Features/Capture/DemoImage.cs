// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kitbar.App.Features.Capture;

/// <summary>Synthetic test pictures for diagnostics (never the user's screen).</summary>
internal static class DemoImage
{
    public static BitmapSource Text(string text, int width = 640, int height = 200)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0xF5, 0xF5, 0xF5), Color.FromRgb(0xDD, 0xE6, 0xF5), 0), null, new Rect(0, 0, width, height));
            var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 36, Brushes.Black, 1.0);
            dc.DrawText(ft, new Point(24, (height - ft.Height) / 2));
        }
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    public static BitmapSource Qr(string content, int size = 300)
    {
        var writer = new ZXing.BarcodeWriterGeneric { Format = ZXing.BarcodeFormat.QR_CODE, Options = new ZXing.Common.EncodingOptions { Width = size, Height = size, Margin = 2 } };
        var matrix = writer.Encode(content);
        var pixels = new byte[matrix.Width * matrix.Height * 4];
        for (int y = 0; y < matrix.Height; y++)
            for (int x = 0; x < matrix.Width; x++)
            {
                byte v = matrix[x, y] ? (byte)0 : (byte)255;
                int i = (y * matrix.Width + x) * 4;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = v;
                pixels[i + 3] = 255;
            }
        var bmp = BitmapSource.Create(matrix.Width, matrix.Height, 96, 96, PixelFormats.Bgra32, null, pixels, matrix.Width * 4);
        bmp.Freeze();
        return bmp;
    }
}
