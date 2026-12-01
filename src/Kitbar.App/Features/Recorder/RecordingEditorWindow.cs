// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Kitbar.App.Features.MediaTools;
using Kitbar.App.Services;
using Kitbar.App.UI;

namespace Kitbar.App.Features.Recorder;

/// <summary>Preview a finished recording, trim it, and save it as MP4 or GIF.</summary>
internal sealed class RecordingEditorWindow : Window
{
    private readonly string _file;
    private readonly ScreenRecorderSettings _settings;
    private readonly Action<string> _deleted;
    private readonly MediaElement _media = new()
    {
        LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, ScrubbingEnabled = true, Stretch = Stretch.Uniform,
    };
    private readonly Slider _position = new() { Minimum = 0, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _trimStart = new() { Minimum = 0, IsMoveToPointEnabled = true };
    private readonly Slider _trimEnd = new() { Minimum = 0, IsMoveToPointEnabled = true };
    private readonly TextBlock _time = Ui.Label("0:00 / 0:00");
    private readonly TextBlock _trimText = Ui.Muted("");
    private readonly TextBlock _previewError = Ui.Muted("");
    private readonly Button _play;
    private readonly JobPanel _job = new();
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private string _format = "MP4";
    private string? _lastExport;
    private double _duration;
    private bool _playing, _dragging, _syncing;

    public RecordingEditorWindow(string file, ScreenRecorderSettings settings, Action<string> deleted)
    {
        _file = file;
        _settings = settings;
        _deleted = deleted;
        Title = $"{Path.GetFileNameWithoutExtension(file)} · Kitbar";
        Width = 900; Height = 680; MinWidth = 560; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = MediaFiles.Icon();
        Ui.ApplyWindowBackground(this);

        _play = Ui.Button("Play", TogglePlay);
        _play.MinWidth = 72;
        _play.Margin = new Thickness(0, 0, 10, 0);

        var preview = new Grid { Background = Brushes.Black };
        preview.Children.Add(_media);
        _previewError.Foreground = Brushes.White;
        _previewError.HorizontalAlignment = HorizontalAlignment.Center;
        _previewError.VerticalAlignment = VerticalAlignment.Center;
        _previewError.Margin = new Thickness(20);
        preview.Children.Add(_previewError);
        var previewBorder = new Border { Child = preview, CornerRadius = new CornerRadius(6), ClipToBounds = true, Margin = new Thickness(12, 12, 12, 8) };

        var transport = new DockPanel { Margin = new Thickness(12, 0, 12, 4) };
        DockPanel.SetDock(_play, Dock.Left);
        DockPanel.SetDock(_time, Dock.Right);
        _time.Margin = new Thickness(10, 0, 0, 0);
        transport.Children.Add(_play);
        transport.Children.Add(_time);
        transport.Children.Add(_position);

        var trim = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        trim.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        trim.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        trim.RowDefinitions.Add(new RowDefinition());
        trim.RowDefinitions.Add(new RowDefinition());
        AddTrimRow(trim, 0, "Start", _trimStart);
        AddTrimRow(trim, 1, "End", _trimEnd);

        var format = Ui.Combo(["MP4", "GIF"], _format, f => f == "GIF" ? $"GIF (≤ {_settings.GifMaxWidth} px wide, {_settings.GifFps} fps)" : "MP4 video", f => _format = f);
        format.MinWidth = 220;
        format.Margin = new Thickness(0, 0, 8, 6);
        var save = Ui.Button("Save", Save, accent: true);
        var actions = Ui.Wrap(format, save,
            Ui.Button("Copy file", CopyFile),
            Ui.Button("Show in folder", () => MediaFiles.ShowInFolder(_lastExport is { } e && File.Exists(e) ? e : _file)),
            Ui.Button("Delete", Delete));
        _job.BusyChanged += busy => { save.IsEnabled = !busy; format.IsEnabled = !busy; };

        var bottom = Ui.Card(Ui.Stack(
            Ui.Label("Trim", bold: true), trim, _trimText, Ui.Spacer(6), actions, _job), margin: new Thickness(12, 4, 12, 12));

        var root = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        DockPanel.SetDock(transport, Dock.Bottom);
        root.Children.Add(bottom);
        root.Children.Add(transport);
        root.Children.Add(previewBorder);
        Content = root;

        _media.MediaOpened += (_, _) =>
        {
            if (_media.NaturalDuration.HasTimeSpan) SetDuration(_media.NaturalDuration.TimeSpan.TotalSeconds);
            _media.Pause();
            _media.Position = TimeSpan.Zero;
        };
        _media.MediaFailed += (_, e) =>
        {
            Log.Error("Recording preview failed", e.ErrorException);
            _previewError.Text = "The preview can't be shown on this PC (the video itself is fine). You can still trim and save it.";
        };
        _media.MediaEnded += (_, _) => { SetPlaying(false); Seek(_trimStart.Value); };

        _position.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _dragging = true));
        _position.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => { _dragging = false; Seek(_position.Value); }));
        _position.ValueChanged += (_, _) => { if (!_syncing) Seek(_position.Value); UpdateTime(); };
        _trimStart.ValueChanged += (_, _) =>
        {
            if (_trimStart.Value > _trimEnd.Value - 0.1) _trimStart.Value = Math.Max(0, _trimEnd.Value - 0.1);
            if (!_syncing) Seek(_trimStart.Value);
            UpdateTrimText();
        };
        _trimEnd.ValueChanged += (_, _) =>
        {
            if (_trimEnd.Value < _trimStart.Value + 0.1) _trimEnd.Value = Math.Min(_duration, _trimStart.Value + 0.1);
            if (!_syncing) Seek(_trimEnd.Value);
            UpdateTrimText();
        };

        _tick.Tick += (_, _) => OnTick();
        Loaded += async (_, _) =>
        {
            _media.Source = new Uri(_file);
            _media.Play(); // opens the file and shows the first frame; paused again in MediaOpened
            _tick.Start();
            try
            {
                if (await Ffmpeg.ProbeDurationAsync(_file) is { } d && _duration <= 0) SetDuration(d.TotalSeconds);
            }
            catch (Exception ex) { Log.Error("Probing recording failed", ex); }
        };
        Closed += (_, _) =>
        {
            _tick.Stop();
            _job.Cancel();
            _media.Close();
            _media.Source = null;
        };
    }

    public string FilePath => _file;

    private static void AddTrimRow(Grid g, int row, string label, Slider slider)
    {
        var l = Ui.Label(label);
        l.Margin = new Thickness(0, 0, 12, 0);
        l.MinWidth = 36;
        Grid.SetRow(l, row);
        Grid.SetRow(slider, row);
        Grid.SetColumn(slider, 1);
        slider.Margin = new Thickness(0, 2, 0, 2);
        g.Children.Add(l);
        g.Children.Add(slider);
    }

    private void SetDuration(double seconds)
    {
        if (seconds <= 0) return;
        bool first = _duration <= 0;
        _duration = seconds;
        _syncing = true;
        _position.Maximum = seconds;
        _trimStart.Maximum = seconds;
        _trimEnd.Maximum = seconds;
        if (first) { _trimStart.Value = 0; _trimEnd.Value = seconds; }
        _syncing = false;
        UpdateTrimText();
        UpdateTime();
    }

    private void OnTick()
    {
        if (!_playing || _dragging) return;
        var pos = _media.Position.TotalSeconds;
        if (_duration > 0 && pos >= _trimEnd.Value - 0.02)
        {
            SetPlaying(false);
            Seek(_trimStart.Value);
            return;
        }
        _syncing = true;
        _position.Value = Math.Min(pos, _position.Maximum);
        _syncing = false;
    }

    private void TogglePlay()
    {
        if (_playing) { SetPlaying(false); return; }
        var pos = _media.Position.TotalSeconds;
        if (pos < _trimStart.Value || pos >= _trimEnd.Value - 0.05) Seek(_trimStart.Value);
        SetPlaying(true);
    }

    private void SetPlaying(bool on)
    {
        _playing = on;
        if (on) _media.Play(); else _media.Pause();
        _play.Content = on ? "Pause" : "Play";
    }

    private void Seek(double seconds)
    {
        _media.Position = TimeSpan.FromSeconds(Math.Max(0, seconds));
        _syncing = true;
        _position.Value = Math.Clamp(seconds, 0, _position.Maximum);
        _syncing = false;
        UpdateTime();
    }

    private static string Fmt(double s)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, s));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss\.f") : t.ToString(@"m\:ss\.f");
    }

    private void UpdateTime() => _time.Text = $"{Fmt(_position.Value)} / {Fmt(_duration)}";

    private void UpdateTrimText() =>
        _trimText.Text = IsTrimmed
            ? $"Keeping {Fmt(_trimStart.Value)} – {Fmt(_trimEnd.Value)} ({Fmt(_trimEnd.Value - _trimStart.Value)})"
            : "Drag Start / End to cut the beginning or end.";

    private bool IsTrimmed => _duration > 0 && (_trimStart.Value > 0.05 || _trimEnd.Value < _duration - 0.05);

    private string BaseName => Path.GetFileNameWithoutExtension(_file);

    /// <summary>Exports with the current trim/format to <paramref name="dest"/>.</summary>
    private async Task<string> ExportAsync(string dest, string format, double start, double end, bool trimmed, JobContext job)
    {
        if (!Ffmpeg.IsAvailable) throw new InvalidOperationException("FFmpeg isn't installed.");
        double length = end - start;
        string args;
        if (format == "GIF")
            args = $"-ss {Ffmpeg.Seconds(start)} -t {Ffmpeg.Seconds(length)} -i {Ffmpeg.Quote(_file)} " +
                   $"-vf \"{Ffmpeg.GifFilter(_settings.GifFps, _settings.GifMaxWidth)}\" -loop 0 {Ffmpeg.Quote(dest)}";
        else if (!trimmed)
        {
            File.Copy(_file, dest, overwrite: true);
            return dest;
        }
        else if (start <= 0.05)
            // Only the end is cut: stream copy is exact enough and instant.
            args = $"-i {Ffmpeg.Quote(_file)} -t {Ffmpeg.Seconds(length)} -map 0 -c copy -movflags +faststart {Ffmpeg.Quote(dest)}";
        else
            // Cutting the start re-encodes so the cut lands on the exact frame (copying would snap to a keyframe).
            args = $"-ss {Ffmpeg.Seconds(start)} -i {Ffmpeg.Quote(_file)} -t {Ffmpeg.Seconds(length)} -map 0 " +
                   $"-c:v libx264 -preset veryfast -crf 20 -pix_fmt yuv420p -c:a aac -b:a 160k -movflags +faststart {Ffmpeg.Quote(dest)}";
        FfmpegResult r;
        try { r = await Ffmpeg.RunAsync(args, TimeSpan.FromSeconds(length), job.Progress, job.Token); }
        catch (OperationCanceledException) { TryDelete(dest); throw; }
        if (!r.Ok)
        {
            TryDelete(dest);
            throw new InvalidOperationException("Export failed: " + r.Error);
        }
        return dest;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private async void Save()
    {
        var format = _format;
        bool trimmed = IsTrimmed;
        if (format == "MP4" && !trimmed)
        {
            _job.Show($"Already saved as {_file}");
            return;
        }
        double start = _trimStart.Value, end = _duration > 0 ? _trimEnd.Value : 0;
        if (end <= start) { _job.Show("Wait until the video is loaded.", error: true); return; }
        var dir = Path.GetDirectoryName(_file)!;
        var dest = format == "GIF" ? MediaFiles.Unique(dir, BaseName, ".gif") : MediaFiles.Unique(dir, BaseName + " (trimmed)", ".mp4");
        string? saved = null;
        await _job.RunAsync(format == "GIF" ? "Making GIF…" : "Saving…", async job =>
        {
            saved = await ExportAsync(dest, format, start, end, trimmed, job);
            return $"Saved {Path.GetFileName(saved)} ({MediaFiles.Size(new FileInfo(saved).Length)})";
        });
        if (saved is not null) _lastExport = saved;
    }

    private async void CopyFile()
    {
        var format = _format;
        bool trimmed = IsTrimmed;
        if (format == "MP4" && !trimmed)
        {
            _job.Show(MediaFiles.CopyToClipboard(_file) ? "Copied the file. Paste it into a chat, mail or folder." : "Couldn't open the clipboard.");
            return;
        }
        double start = _trimStart.Value, end = _trimEnd.Value;
        if (end <= start) return;
        var dir = Path.Combine(Path.GetTempPath(), "Kitbar", "exports", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, BaseName + (format == "GIF" ? ".gif" : ".mp4"));
        string? made = null;
        await _job.RunAsync("Preparing the file…", async job =>
        {
            made = await ExportAsync(dest, format, start, end, trimmed, job);
            return null;
        });
        if (made is not null)
            _job.Show(MediaFiles.CopyToClipboard(made) ? $"Copied {Path.GetFileName(made)}. Paste it into a chat, mail or folder." : "Couldn't open the clipboard.");
    }

    private void Delete()
    {
        if (MessageBox.Show(this, $"Delete {Path.GetFileName(_file)}?\nIt goes to the Recycle Bin.", "Screen recording",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        _job.Cancel();
        _tick.Stop();
        _media.Close();
        _media.Source = null;
        try
        {
            if (File.Exists(_file))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(_file, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        catch (Exception ex)
        {
            Log.Error("Deleting recording failed", ex);
            _job.Show("Couldn't delete it: " + ex.Message, error: true);
            return;
        }
        _deleted(_file);
        Close();
    }
}
