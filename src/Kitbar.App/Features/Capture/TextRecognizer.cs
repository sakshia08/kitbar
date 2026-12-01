// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using ZXing;

namespace Kitbar.App.Features.Capture;

/// <summary>Offline text recognition (Windows OCR) and QR/barcode reading (ZXing), both on this PC only.</summary>
public static class TextRecognizer
{
    public sealed record OcrOutcome(string? Text, string? Problem);

    public static async Task<OcrOutcome> RecognizeAsync(BitmapSource image, bool keepLineBreaks = true)
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine is null)
            return new(null, "No text-recognition language is installed. Add one in Settings → Time & language → Language & region.");

        // Small selections recognize much better when enlarged.
        double scale = image.PixelHeight < 60 || image.PixelWidth < 120 ? 3 : image.PixelHeight < 200 ? 2 : 1;
        double max = OcrEngine.MaxImageDimension;
        scale = Math.Min(scale, Math.Min(max / image.PixelWidth, max / image.PixelHeight));
        BitmapSource input = scale == 1 ? image : new TransformedBitmap(image, new ScaleTransform(scale, scale));

        using var bitmap = ToSoftwareBitmap(input);
        var result = await engine.RecognizeAsync(bitmap).AsTask().ConfigureAwait(false);
        var lines = result.Lines.Select(l => l.Text).Where(t => t.Length > 0).ToList();
        if (lines.Count == 0) return new(null, "No text found there.");
        return new(keepLineBreaks ? string.Join(Environment.NewLine, lines) : string.Join(" ", lines), null);
    }

    public static string? DecodeBarcode(BitmapSource image)
    {
        var (pixels, w, h) = Bgra(image);
        var reader = new BarcodeReaderGeneric { AutoRotate = true, Options = { TryHarder = true, TryInverted = true } };
        var result = reader.Decode(new RGBLuminanceSource(pixels, w, h, RGBLuminanceSource.BitmapFormat.BGRA32));
        return result?.Text;
    }

    private static (byte[] Pixels, int Width, int Height) Bgra(BitmapSource image)
    {
        var src = image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        int w = src.PixelWidth, h = src.PixelHeight;
        var pixels = new byte[w * h * 4];
        src.CopyPixels(pixels, w * 4, 0);
        return (pixels, w, h);
    }

    public static SoftwareBitmap ToSoftwareBitmap(BitmapSource image)
    {
        var (pixels, w, h) = Bgra(image);
        return SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Premultiplied);
    }
}
