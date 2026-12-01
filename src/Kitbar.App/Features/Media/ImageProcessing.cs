// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kitbar.App.Services;

namespace Kitbar.App.Features.MediaTools;

internal sealed record ImageJobOptions(string Format, int Quality, int MaxWidth, int MaxHeight, string Watermark);

/// <summary>Image convert / resize / watermark with WPF imaging, and OCR with Windows.Media.Ocr.</summary>
internal static class ImageProcessing
{
    public static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".jfif", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic", ".heif", ".jxr", ".wdp", ".ico"];

    public static bool IsImage(string path) => ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Runs <paramref name="work"/> on a fresh STA thread (WPF imaging and drawing are happiest there).</summary>
    public static Task<T> RunSta<T>(Func<T> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try { tcs.SetResult(work()); }
            catch (Exception ex) { tcs.SetException(ex); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true, Name = "Kitbar media" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return tcs.Task;
    }

    /// <summary>Decodes the first frame and applies the EXIF orientation so photos come out upright.</summary>
    public static BitmapSource Load(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        BitmapSource frame = decoder.Frames[0];
        int orientation = 1;
        try
        {
            if (frame.Metadata is BitmapMetadata md && md.GetQuery("System.Photo.Orientation") is ushort o) orientation = o;
        }
        catch (Exception) { /* no or unreadable metadata */ }
        Transform? transform = orientation switch
        {
            2 => new ScaleTransform(-1, 1),
            3 => new RotateTransform(180),
            4 => new ScaleTransform(1, -1),
            5 => new TransformGroup { Children = { new ScaleTransform(-1, 1), new RotateTransform(270) } },
            6 => new RotateTransform(90),
            7 => new TransformGroup { Children = { new ScaleTransform(-1, 1), new RotateTransform(90) } },
            8 => new RotateTransform(270),
            _ => null,
        };
        if (transform is not null) frame = new TransformedBitmap(frame, transform);
        frame.Freeze();
        return frame;
    }

    /// <summary>Converts one image; returns the output path. Call on an STA thread (see <see cref="RunSta{T}"/>).</summary>
    public static string Convert(string input, ImageJobOptions o, CancellationToken ct)
    {
        var src = Load(input);
        int w = src.PixelWidth, h = src.PixelHeight;
        double scale = 1;
        if (o.MaxWidth > 0 && w > o.MaxWidth) scale = Math.Min(scale, (double)o.MaxWidth / w);
        if (o.MaxHeight > 0 && h > o.MaxHeight) scale = Math.Min(scale, (double)o.MaxHeight / h);
        int nw = Math.Max(1, (int)Math.Round(w * scale)), nh = Math.Max(1, (int)Math.Round(h * scale));

        bool opaque = o.Format == "JPEG";
        var dv = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
        using (var dc = dv.RenderOpen())
        {
            var rect = new Rect(0, 0, nw, nh);
            if (opaque) dc.DrawRectangle(Brushes.White, null, rect);
            dc.DrawImage(src, rect);
            if (!string.IsNullOrWhiteSpace(o.Watermark)) DrawWatermark(dc, o.Watermark.Trim(), nw, nh);
        }
        var rtb = new RenderTargetBitmap(nw, nh, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        ct.ThrowIfCancellationRequested();

        var dir = Path.Combine(Path.GetDirectoryName(input)!, "converted");
        Directory.CreateDirectory(dir);
        var name = Path.GetFileNameWithoutExtension(input);
        string ext = o.Format switch { "JPEG" => ".jpg", "WebP" => ".webp", _ => ".png" };
        var output = MediaFiles.Unique(dir, name, ext);

        if (o.Format == "WebP")
        {
            var tmp = Path.Combine(Path.GetTempPath(), $"kitbar-{Guid.NewGuid():N}.png");
            try
            {
                Save(new PngBitmapEncoder(), new FormatConvertedBitmap(rtb, PixelFormats.Bgra32, null, 0), tmp);
                var r = Ffmpeg.RunAsync($"-i {Ffmpeg.Quote(tmp)} -c:v libwebp -quality {o.Quality} -compression_level 5 {Ffmpeg.Quote(output)}", null, null, ct)
                    .GetAwaiter().GetResult();
                if (!r.Ok) { TryDelete(output); throw new InvalidOperationException("WebP: " + r.Error); }
            }
            finally { TryDelete(tmp); }
        }
        else if (o.Format == "JPEG")
            Save(new JpegBitmapEncoder { QualityLevel = Math.Clamp(o.Quality, 1, 100) }, new FormatConvertedBitmap(rtb, PixelFormats.Bgr24, null, 0), output);
        else
            Save(new PngBitmapEncoder(), new FormatConvertedBitmap(rtb, PixelFormats.Bgra32, null, 0), output);
        return output;
    }

    private static void Save(BitmapEncoder encoder, BitmapSource image, string path)
    {
        encoder.Frames.Add(BitmapFrame.Create(image));
        try
        {
            using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            encoder.Save(fs);
        }
        catch { TryDelete(path); throw; }
    }

    private static void DrawWatermark(DrawingContext dc, string text, int w, int h)
    {
        double size = Math.Max(10, Math.Min(w, h) * 0.045);
        var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        FormattedText Make(Brush b) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, b, 1.0);
        var shadow = Make(new SolidColorBrush(Color.FromArgb(0x60, 0, 0, 0)));
        var fill = Make(new SolidColorBrush(Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF)));
        double margin = size * 0.6;
        double x = Math.Max(0, w - fill.Width - margin), y = Math.Max(0, h - fill.Height - margin);
        double off = Math.Max(1, size / 18);
        dc.DrawText(shadow, new Point(x + off, y + off));
        dc.DrawText(fill, new Point(x, y));
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Encodes an image as PNG bytes, scaled down to fit <paramref name="maxDimension"/> (0 = no limit).</summary>
    public static byte[] ToPng(BitmapSource src, int maxDimension)
    {
        int w = src.PixelWidth, h = src.PixelHeight;
        if (maxDimension > 0 && Math.Max(w, h) > maxDimension)
        {
            double s = (double)maxDimension / Math.Max(w, h);
            src = new TransformedBitmap(src, new ScaleTransform(s, s));
        }
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0)));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>Recognizes text in an image file with the Windows OCR engine for the user's languages.</summary>
    public static async Task<string> OcrAsync(string path, CancellationToken ct)
    {
        var engine = global::Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages()
            ?? throw new InvalidOperationException("Windows has no text recognition for your languages. Add a language with \"Optical character recognition\" in Settings › Time & language › Language.");
        int max = (int)global::Windows.Media.Ocr.OcrEngine.MaxImageDimension;
        var png = await RunSta(() => ToPng(Load(path), max));
        ct.ThrowIfCancellationRequested();
        using var ms = new MemoryStream(png);
        using var ras = ms.AsRandomAccessStream();
        var decoder = await global::Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(ras).AsTask(ct);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(
            global::Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, global::Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied).AsTask(ct);
        var result = await engine.RecognizeAsync(bitmap).AsTask(ct);
        return string.Join(Environment.NewLine, result.Lines.Select(l => l.Text));
    }

    /// <summary>Saves a clipboard image as a temporary PNG so it can go through the same file-based tools.</summary>
    public static string SaveTemp(BitmapSource image)
    {
        var dir = Path.Combine(Path.GetTempPath(), "Kitbar", "pasted");
        Directory.CreateDirectory(dir);
        var path = MediaFiles.Unique(dir, $"Pasted image {DateTime.Now:HHmmss}", ".png");
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(image));
        using var fs = File.Create(path);
        enc.Save(fs);
        return path;
    }
}
