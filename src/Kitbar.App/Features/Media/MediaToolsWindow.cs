// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Kitbar.App.Services;
using Kitbar.App.UI;

namespace Kitbar.App.Features.MediaTools;

/// <summary>Drop zone ("drop files here or click to browse") plus the list of chosen files.</summary>
internal sealed class FileList : StackPanel
{
    private readonly Func<string, bool> _accepts;
    private readonly string _filter;
    private readonly bool _multiple;
    private readonly ListBox _list = new() { MaxHeight = 150, Margin = new Thickness(0, 6, 0, 0), BorderThickness = new Thickness(0) };
    private readonly Button _clear;

    public List<string> Files { get; } = [];
    public event Action? Changed;

    public FileList(string prompt, string filter, Func<string, bool> accepts, bool multiple)
    {
        _accepts = accepts;
        _filter = filter;
        _multiple = multiple;

        var dash = new Rectangle { StrokeThickness = 1.5, StrokeDashArray = [4, 3], RadiusX = 8, RadiusY = 8 };
        dash.SetResourceReference(Shape.StrokeProperty, Theme.Muted);
        var text = Ui.Muted(prompt);
        text.FontSize = 13;
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.VerticalAlignment = VerticalAlignment.Center;
        text.TextAlignment = TextAlignment.Center;
        text.Margin = new Thickness(12);
        var zone = new Grid { MinHeight = 76, Cursor = Cursors.Hand, Background = Brushes.Transparent, Children = { dash, text } };
        zone.MouseLeftButtonUp += (_, _) => Browse();
        Children.Add(zone);

        _list.Visibility = Visibility.Collapsed;
        _list.Background = Brushes.Transparent;
        Children.Add(_list);
        _clear = Ui.Button(multiple ? "Clear list" : "Clear", () => { Files.Clear(); Refresh(); });
        _clear.Visibility = Visibility.Collapsed;
        _clear.Margin = new Thickness(0, 4, 0, 0);
        _clear.HorizontalAlignment = HorizontalAlignment.Left;
        Children.Add(_clear);
    }

    public bool Accepts(string path) => _accepts(path);

    /// <summary>Adds the files this list accepts; returns how many were added.</summary>
    public int Add(IEnumerable<string> paths)
    {
        var ok = paths.Where(p => File.Exists(p) && _accepts(p)).ToList();
        if (ok.Count == 0) return 0;
        if (!_multiple) { Files.Clear(); ok = ok.Take(1).ToList(); }
        foreach (var p in ok)
            if (!Files.Contains(p, StringComparer.OrdinalIgnoreCase)) Files.Add(p);
        Refresh();
        return ok.Count;
    }

    private void Browse()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = _filter, Multiselect = _multiple };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) Add(dlg.FileNames);
    }

    private void Refresh()
    {
        _list.Items.Clear();
        foreach (var f in Files)
        {
            long size = 0;
            try { size = new FileInfo(f).Length; } catch (IOException) { }
            var item = new ListBoxItem { Content = $"{System.IO.Path.GetFileName(f)}  ·  {MediaFiles.Size(size)}", ToolTip = f, Padding = new Thickness(6, 2, 6, 2) };
            item.SetResourceReference(Control.ForegroundProperty, Theme.Text);
            _list.Items.Add(item);
        }
        _list.Visibility = _clear.Visibility = Files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Changed?.Invoke();
    }
}

/// <summary>Compress videos, make GIFs, convert images and extract text, all from dropped files.</summary>
internal sealed class MediaToolsWindow : Window
{
    private static readonly string[] VideoExtensions = [".mp4", ".mov", ".mkv", ".avi", ".webm", ".wmv", ".m4v", ".flv", ".mpg", ".mpeg", ".3gp", ".ts", ".mts", ".m2ts"];
    private const string VideoFilter = "Videos|*.mp4;*.mov;*.mkv;*.avi;*.webm;*.wmv;*.m4v;*.flv;*.mpg;*.mpeg;*.3gp;*.ts;*.mts;*.m2ts|All files|*.*";
    private const string ImageFilter = "Images|*.png;*.jpg;*.jpeg;*.jfif;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.heic;*.heif;*.jxr;*.wdp;*.ico|All files|*.*";

    private readonly MediaToolsSettings _s;
    private readonly Action _save;
    private readonly TabControl _tabs = new() { Margin = new Thickness(12) };
    private readonly List<(TabItem Tab, FileList Files, JobPanel Job)> _tools = [];

    public MediaToolsWindow(MediaToolsSettings settings, Action save)
    {
        _s = settings;
        _save = save;
        Title = "Media tools";
        Width = 640; Height = 680; MinWidth = 480; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = MediaFiles.Icon();
        Ui.ApplyWindowBackground(this);
        AllowDrop = true;

        AddTool("Compress video", CompressTab());
        AddTool("Video → GIF", GifTab());
        AddTool("Images", ImagesTab());
        AddTool("Extract text", OcrTab());
        _tabs.SelectedIndex = Math.Clamp(_s.LastTab, 0, _tools.Count - 1);
        _tabs.SelectionChanged += (_, e) => { if (e.Source == _tabs) { _s.LastTab = _tabs.SelectedIndex; _save(); } };
        Content = _tabs;

        DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) Route(Expand(paths));
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && e.OriginalSource is not TextBox) { Paste(); e.Handled = true; }
        };
        Closing += (_, _) => { foreach (var t in _tools) t.Job.Cancel(); };
    }

    public void SelectTab(int index) => _tabs.SelectedIndex = Math.Clamp(index, 0, _tools.Count - 1);

    private void AddTool(string header, (FrameworkElement Content, FileList Files, JobPanel Job) tool)
    {
        var tab = new TabItem { Header = header, Content = Ui.Scroll(new Border { Padding = new Thickness(4, 12, 4, 4), Child = tool.Content }) };
        _tabs.Items.Add(tab);
        _tools.Add((tab, tool.Files, tool.Job));
    }

    private static IEnumerable<string> Expand(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            if (Directory.Exists(p))
            {
                IEnumerable<string> inner;
                try { inner = Directory.EnumerateFiles(p).ToList(); } catch (Exception) { continue; }
                foreach (var f in inner) yield return f;
            }
            else yield return p;
        }
    }

    /// <summary>Adds files to the current tab, or switches to the first tab that takes them.</summary>
    private void Route(IEnumerable<string> files)
    {
        var list = files.ToList();
        int current = _tabs.SelectedIndex;
        if (current >= 0 && _tools[current].Files.Add(list) > 0) return;
        for (int i = 0; i < _tools.Count; i++)
        {
            if (_tools[i].Files.Add(list) > 0) { _tabs.SelectedIndex = i; return; }
        }
        Osd.Show("Those files aren't videos or images");
    }

    private void Paste()
    {
        try
        {
            if (System.Windows.Clipboard.ContainsFileDropList())
            {
                Route(Expand(System.Windows.Clipboard.GetFileDropList().Cast<string>()));
                return;
            }
            if (System.Windows.Clipboard.ContainsImage() && System.Windows.Clipboard.GetImage() is { } img)
                Route([ImageProcessing.SaveTemp(img)]);
        }
        catch (Exception ex) { Log.Error("Pasting into media tools failed", ex); }
    }

    private static Grid Row(string label, UIElement control, string? hint = null) => Ui.Row(label, control, hint);

    private static bool IsVideo(string p) => VideoExtensions.Contains(System.IO.Path.GetExtension(p).ToLowerInvariant());

    private static StackPanel Actions(params UIElement[] items)
    {
        var s = Ui.Horizontal(items);
        s.Margin = new Thickness(0, 8, 0, 4);
        return s;
    }

    // ───────────────────────────── Compress video ─────────────────────────────

    private (FrameworkElement, FileList, JobPanel) CompressTab()
    {
        var files = new FileList("Drop videos here or click to browse", VideoFilter, IsVideo, multiple: true);
        var job = new JobPanel();
        var quality = Ui.Combo(["Small", "Balanced", "High"], _s.CompressQuality,
            q => q switch { "Small" => "Small file", "High" => "High quality", _ => "Balanced" },
            q => { _s.CompressQuality = q; _save(); });
        var height = Ui.Combo([0, 1080, 720, 480], _s.CompressMaxHeight, h => h == 0 ? "Original" : $"{h}p", h => { _s.CompressMaxHeight = h; _save(); });
        var go = Ui.Button("Compress", () => _ = Compress(files, job), accent: true);
        job.BusyChanged += b => go.IsEnabled = !b;
        var content = Ui.Stack(
            FfmpegUi.InstallPrompt(),
            files,
            Row("Quality", quality),
            Row("Maximum height", height, "Smaller videos are never enlarged."),
            Ui.Muted("Saved next to each original as \"name (compressed).mp4\" (H.264 + AAC)."),
            Actions(go), job);
        return (content, files, job);
    }

    private async Task Compress(FileList files, JobPanel job)
    {
        var inputs = files.Files.ToList();
        if (inputs.Count == 0) { job.Show("Add a video first.", error: true); return; }
        if (!Ffmpeg.IsAvailable) { job.Show("Install FFmpeg first (button above).", error: true); return; }
        int crf = _s.CompressQuality switch { "Small" => 30, "High" => 22, _ => 26 };
        int maxH = _s.CompressMaxHeight;
        await job.RunAsync("Compressing…", async ctx =>
        {
            var report = new StringBuilder();
            int failed = 0;
            for (int i = 0; i < inputs.Count; i++)
            {
                var input = inputs[i];
                var name = System.IO.Path.GetFileName(input);
                ctx.Status(inputs.Count > 1 ? $"Compressing {name} ({i + 1} of {inputs.Count})…" : $"Compressing {name}…");
                var dir = System.IO.Path.GetDirectoryName(input)!;
                var output = MediaFiles.Unique(dir, System.IO.Path.GetFileNameWithoutExtension(input) + " (compressed)", ".mp4");
                var duration = await Ffmpeg.ProbeDurationAsync(input, ctx.Token);
                int index = i;
                var progress = new Progress<double>(p => ctx.Progress.Report((index + p) / inputs.Count));
                // libx264 + yuv420p needs even width and height
                var scale = maxH > 0 ? $"-vf \"scale=-2:'trunc(min({maxH},ih)/2)*2'\" " : "-vf \"scale=trunc(iw/2)*2:trunc(ih/2)*2\" ";
                var args = $"-i {Ffmpeg.Quote(input)} -map 0:v:0 -map 0:a? -c:v libx264 -preset medium -crf {crf} {scale}" +
                           $"-pix_fmt yuv420p -c:a aac -b:a 128k -movflags +faststart {Ffmpeg.Quote(output)}";
                FfmpegResult r;
                try { r = await Ffmpeg.RunAsync(args, duration, progress, ctx.Token); }
                catch (OperationCanceledException) { TryDelete(output); throw; }
                if (!r.Ok)
                {
                    TryDelete(output);
                    failed++;
                    report.AppendLine($"{name}: failed ({r.Error})");
                    continue;
                }
                long before = new FileInfo(input).Length, after = new FileInfo(output).Length;
                double change = before > 0 ? (after - before) * 100.0 / before : 0;
                report.AppendLine($"{name}: {MediaFiles.Size(before)} → {MediaFiles.Size(after)} ({change:+0;−0}%)" +
                                  (after >= before ? " — already well compressed" : ""));
            }
            if (failed == inputs.Count) throw new InvalidOperationException(report.ToString().Trim());
            return report.ToString().Trim();
        });
    }

    // ───────────────────────────── Video → GIF ─────────────────────────────

    private (FrameworkElement, FileList, JobPanel) GifTab()
    {
        var files = new FileList("Drop a video here or click to browse", VideoFilter, IsVideo, multiple: false);
        var job = new JobPanel();
        var fps = Ui.Combo([10, 12, 15, 20], _s.GifFps, f => $"{f} fps", f => { _s.GifFps = f; _save(); });
        var width = Ui.Combo([320, 480, 640, 800, 1024, 0], _s.GifWidth, w => w == 0 ? "Original" : $"{w} px", w => { _s.GifWidth = w; _save(); });
        var start = new TextBox { Text = "0", MinWidth = 160 };
        var length = new TextBox { Text = "", MinWidth = 160 };
        var go = Ui.Button("Make GIF", () => _ = MakeGif(files, start.Text, length.Text, job), accent: true);
        job.BusyChanged += b => go.IsEnabled = !b;
        var content = Ui.Stack(
            FfmpegUi.InstallPrompt(),
            files,
            Row("Frame rate", fps),
            Row("Width (at most)", width),
            Row("Start", start, "Seconds or m:ss"),
            Row("Length", length, "Seconds or m:ss. Empty: to the end."),
            Ui.Muted("GIFs get big fast: keep them short and narrow. Saved next to the video."),
            Actions(go), job);
        return (content, files, job);
    }

    private async Task MakeGif(FileList files, string startText, string lengthText, JobPanel job)
    {
        if (files.Files.FirstOrDefault() is not { } input) { job.Show("Add a video first.", error: true); return; }
        if (!Ffmpeg.IsAvailable) { job.Show("Install FFmpeg first (button above).", error: true); return; }
        if (!TryParseTime(startText, out var start)) { job.Show("Start isn't a time (use seconds or m:ss).", error: true); return; }
        double? length = null;
        if (!string.IsNullOrWhiteSpace(lengthText))
        {
            if (!TryParseTime(lengthText, out var l) || l <= 0) { job.Show("Length isn't a time (use seconds or m:ss).", error: true); return; }
            length = l;
        }
        int fps = _s.GifFps, width = _s.GifWidth;
        await job.RunAsync("Making GIF…", async ctx =>
        {
            var total = await Ffmpeg.ProbeDurationAsync(input, ctx.Token);
            if (total is { } t && start >= t.TotalSeconds) throw new InvalidOperationException($"The video is only {t.TotalSeconds:0.#} s long.");
            double? span = length ?? (total is { } tt ? tt.TotalSeconds - start : null);
            var dir = System.IO.Path.GetDirectoryName(input)!;
            var output = MediaFiles.Unique(dir, System.IO.Path.GetFileNameWithoutExtension(input), ".gif");
            var args = $"-ss {Ffmpeg.Seconds(start)} " + (length is { } l2 ? $"-t {Ffmpeg.Seconds(l2)} " : "") +
                       $"-i {Ffmpeg.Quote(input)} -vf \"{Ffmpeg.GifFilter(fps, width > 0 ? width : null)}\" -loop 0 {Ffmpeg.Quote(output)}";
            FfmpegResult r;
            try { r = await Ffmpeg.RunAsync(args, span is { } s ? TimeSpan.FromSeconds(s) : null, ctx.Progress, ctx.Token); }
            catch (OperationCanceledException) { TryDelete(output); throw; }
            if (!r.Ok) { TryDelete(output); throw new InvalidOperationException("Making the GIF failed: " + r.Error); }
            return $"Saved {System.IO.Path.GetFileName(output)} ({MediaFiles.Size(new FileInfo(output).Length)}) next to the video.";
        });
    }

    private static bool TryParseTime(string text, out double seconds)
    {
        seconds = 0;
        text = text.Trim().Replace(',', '.');
        if (text.Length == 0) return true;
        double total = 0;
        foreach (var part in text.Split(':'))
        {
            if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v < 0) return false;
            total = total * 60 + v;
        }
        seconds = total;
        return true;
    }

    // ───────────────────────────── Images ─────────────────────────────

    private (FrameworkElement, FileList, JobPanel) ImagesTab()
    {
        var files = new FileList("Drop images here or click to browse (or paste with Ctrl+V)", ImageFilter, ImageProcessing.IsImage, multiple: true);
        var job = new JobPanel();
        var formatHost = new ContentControl();
        var qualityLabel = Ui.Label("");
        qualityLabel.MinWidth = 40;
        var quality = new Slider { Minimum = 10, Maximum = 100, TickFrequency = 5, IsSnapToTickEnabled = true, Width = 180, Value = Math.Clamp(_s.Quality, 10, 100), VerticalAlignment = VerticalAlignment.Center };
        quality.ValueChanged += (_, _) => { _s.Quality = (int)quality.Value; qualityLabel.Text = $"{_s.Quality}"; _save(); };
        qualityLabel.Text = $"{(int)quality.Value}";
        var qualityRow = Row("Quality", Ui.Horizontal(quality, qualityLabel), "Lower is smaller.");
        qualityLabel.Margin = new Thickness(10, 0, 0, 0);

        string EffectiveFormat() => _s.ImageFormat == "WebP" && !Ffmpeg.IsAvailable ? "PNG" : _s.ImageFormat is "JPEG" or "WebP" ? _s.ImageFormat : "PNG";
        void UpdateQuality() => qualityRow.Visibility = EffectiveFormat() == "PNG" ? Visibility.Collapsed : Visibility.Visible;
        void BuildFormat()
        {
            List<string> formats = Ffmpeg.IsAvailable ? ["PNG", "JPEG", "WebP"] : ["PNG", "JPEG"];
            formatHost.Content = Ui.Combo(formats, EffectiveFormat(), f => f, f => { _s.ImageFormat = f; _save(); UpdateQuality(); });
            UpdateQuality();
        }
        BuildFormat();
        void OnFfmpeg() => Dispatcher.BeginInvoke(BuildFormat);
        Ffmpeg.AvailabilityChanged += OnFfmpeg;
        Closed += (_, _) => Ffmpeg.AvailabilityChanged -= OnFfmpeg;

        var maxW = new TextBox { Text = _s.MaxWidth > 0 ? _s.MaxWidth.ToString() : "", MinWidth = 100 };
        var maxH = new TextBox { Text = _s.MaxHeight > 0 ? _s.MaxHeight.ToString() : "", MinWidth = 100 };
        var mark = new TextBox { Text = _s.Watermark, MinWidth = 220 };
        maxW.TextChanged += (_, _) => { _s.MaxWidth = int.TryParse(maxW.Text, out var v) && v > 0 ? v : 0; _save(); };
        maxH.TextChanged += (_, _) => { _s.MaxHeight = int.TryParse(maxH.Text, out var v) && v > 0 ? v : 0; _save(); };
        mark.TextChanged += (_, _) => { _s.Watermark = mark.Text; _save(); };

        string? outputDir = null;
        var openFolder = Ui.Button("Open output folder", () => { if (outputDir is not null) MediaFiles.Open(outputDir); });
        openFolder.Visibility = Visibility.Collapsed;
        var go = Ui.Button("Convert", async () =>
        {
            var inputs = files.Files.ToList();
            if (inputs.Count == 0) { job.Show("Add an image first.", error: true); return; }
            var o = new ImageJobOptions(EffectiveFormat(), _s.Quality, _s.MaxWidth, _s.MaxHeight, _s.Watermark);
            openFolder.Visibility = Visibility.Collapsed;
            string? lastOut = null;
            await job.RunAsync("Converting…", async ctx =>
            {
                var (done, errors, last) = await ImageProcessing.RunSta(() =>
                {
                    int ok = 0;
                    var errs = new List<string>();
                    string? lastPath = null;
                    for (int i = 0; i < inputs.Count; i++)
                    {
                        ctx.Token.ThrowIfCancellationRequested();
                        ctx.Status($"Converting {System.IO.Path.GetFileName(inputs[i])} ({i + 1} of {inputs.Count})…");
                        try { lastPath = ImageProcessing.Convert(inputs[i], o, ctx.Token); ok++; }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex)
                        {
                            Log.Error($"Converting {inputs[i]} failed", ex);
                            errs.Add($"{System.IO.Path.GetFileName(inputs[i])}: {ex.Message}");
                        }
                        ctx.Progress.Report((i + 1.0) / inputs.Count);
                    }
                    return (ok, errs, lastPath);
                });
                lastOut = last;
                if (done == 0) throw new InvalidOperationException(string.Join("\n", errors));
                var text = $"Converted {done} image{(done == 1 ? "" : "s")} into the \"converted\" folder.";
                if (errors.Count > 0) text += $"\n{errors.Count} failed:\n" + string.Join("\n", errors);
                return text;
            });
            if (lastOut is not null)
            {
                outputDir = System.IO.Path.GetDirectoryName(lastOut);
                openFolder.Visibility = Visibility.Visible;
            }
        }, accent: true);
        job.BusyChanged += b => go.IsEnabled = !b;

        var content = Ui.Stack(
            files,
            Row("Format", formatHost, Ffmpeg.IsAvailable ? null : "WebP appears here once FFmpeg is installed."),
            qualityRow,
            Row("Maximum width", maxW, "Pixels. Empty: keep."),
            Row("Maximum height", maxH, "Pixels. Empty: keep. The aspect ratio is always kept."),
            Row("Watermark", mark, "Optional text in the bottom-right corner."),
            Ui.Muted("Results go into a \"converted\" folder next to the originals; the originals stay untouched."),
            Actions(go, openFolder), job);
        return (content, files, job);
    }

    // ───────────────────────────── Extract text ─────────────────────────────

    private (FrameworkElement, FileList, JobPanel) OcrTab()
    {
        var files = new FileList("Drop images or screenshots here, click to browse, or paste with Ctrl+V", ImageFilter, ImageProcessing.IsImage, multiple: true);
        var job = new JobPanel();
        var output = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 160, MaxHeight = 320,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Segoe UI"), Margin = new Thickness(0, 6, 0, 6),
        };
        var copy = Ui.Button("Copy text", () =>
        {
            if (output.Text.Length > 0 && ClipboardMonitor.Retry(() => System.Windows.Clipboard.SetText(output.Text))) job.Show("Copied.");
        });
        var go = Ui.Button("Extract text", async () =>
        {
            var inputs = files.Files.ToList();
            if (inputs.Count == 0) { job.Show("Add an image first.", error: true); return; }
            string? text = null;
            await job.RunAsync("Reading text…", async ctx =>
            {
                var sb = new StringBuilder();
                for (int i = 0; i < inputs.Count; i++)
                {
                    ctx.Status($"Reading {System.IO.Path.GetFileName(inputs[i])}…");
                    var t = await ImageProcessing.OcrAsync(inputs[i], ctx.Token);
                    if (inputs.Count > 1) sb.AppendLine($"── {System.IO.Path.GetFileName(inputs[i])} ──");
                    sb.AppendLine(t);
                    if (inputs.Count > 1) sb.AppendLine();
                    ctx.Progress.Report((i + 1.0) / inputs.Count);
                }
                text = sb.ToString().TrimEnd();
                return text.Length == 0 ? "No text found." : $"Found {text.Split('\n').Length} line(s).";
            });
            if (text is not null) output.Text = text;
        }, accent: true);
        var paste = Ui.Button("Paste image", Paste);
        job.BusyChanged += b => go.IsEnabled = !b;
        var content = Ui.Stack(
            files,
            Actions(go, paste),
            job,
            output,
            Ui.Wrap(copy),
            Ui.Muted("Uses Windows' built-in text recognition for your display languages; nothing leaves this PC."));
        return (content, files, job);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
