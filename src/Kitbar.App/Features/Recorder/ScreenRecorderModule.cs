// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Kitbar.App.Features.Capture;
using Kitbar.App.Features.MediaTools;
using Kitbar.App.Features.Sound;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;
using NAudio.CoreAudioApi;

namespace Kitbar.App.Features.Recorder;

public sealed class ScreenRecorderSettings
{
    public string Shortcut { get; set; } = "Ctrl+Alt+Win+R";
    public int Fps { get; set; } = 30;
    public bool ShowCursor { get; set; } = true;
    public bool SystemAudio { get; set; } = true;
    public bool Microphone { get; set; }
    /// <summary>Empty: the default microphone.</summary>
    public string MicDeviceId { get; set; } = "";
    /// <summary>Mix system audio and microphone into one track (many players only play the first track).</summary>
    public bool MixAudio { get; set; } = true;
    public bool Countdown { get; set; } = true;
    /// <summary>Empty: Videos\Kitbar.</summary>
    public string SaveFolder { get; set; } = "";
    public int GifMaxWidth { get; set; } = 800;
    public int GifFps { get; set; } = 12;
    public string LastRecording { get; set; } = "";
}

/// <summary>Records an area of the screen (GDI capture piped to FFmpeg, WASAPI audio), then opens an editor to trim and export.</summary>
public sealed class ScreenRecorderModule(FeatureContext ctx) : FeatureModule<ScreenRecorderSettings>(ctx, "screenRecorder"), ICommandProvider
{
    private enum State { Idle, Selecting, Countdown, Starting, Recording, Finishing }

    private static readonly System.Drawing.Color Red = System.Drawing.Color.FromArgb(232, 17, 35);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly List<Window> _windows = [];
    private State _state;
    private RecordingSession? _session;
    private RecordingBorder? _border;
    private RecordingControlBar? _bar;
    private CancellationTokenSource? _countdown;
    private DateTime _startedAt;

    public bool IsRecording => _state == State.Recording;

    private string SaveFolder => string.IsNullOrWhiteSpace(Settings.SaveFolder)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Kitbar")
        : Settings.SaveFolder;

    protected override void OnStart()
    {
        _timer.Tick += OnTimer;
        Track(() => { _timer.Stop(); _timer.Tick -= OnTimer; });
        Hotkey(Settings.Shortcut, Toggle);
        Task.Run(CleanTemp);
    }

    protected override void OnStop()
    {
        _countdown?.Cancel();
        if (_session is { } s)
        {
            // Quitting (or removing the feature) while recording: finish and save now, with a time limit,
            // because the app may exit right after this returns.
            _session = null;
            CloseOverlays();
            Ctx.Tray.SetBadge(Id, false, Red, "");
            try
            {
                var saved = Task.Run(async () =>
                {
                    var temp = await s.FinishAsync(null, CancellationToken.None).ConfigureAwait(false);
                    Directory.CreateDirectory(SaveFolder);
                    var dest = MediaFiles.Unique(SaveFolder, $"Recording {_startedAt:yyyy-MM-dd HHmmss}", ".mp4");
                    File.Move(temp, dest);
                    return dest;
                });
                if (saved.Wait(TimeSpan.FromSeconds(30)))
                {
                    Settings.LastRecording = saved.Result;
                    SaveSettings();
                    Log.Info($"Saved screen recording on stop: {saved.Result}");
                    s.DeleteTemp();
                }
                else Log.Error("Saving the recording took too long on exit; the raw files are in " + System.IO.Path.GetTempPath());
            }
            catch (Exception ex) { Log.Error("Saving the recording on exit failed", ex); }
        }
        foreach (var w in _windows.ToList()) w.Close();
        _windows.Clear();
    }

    private void Toggle()
    {
        switch (_state)
        {
            case State.Recording: _ = StopAsync(); break;
            case State.Starting: break; // wait until capture has really started
            case State.Countdown: _countdown?.Cancel(); break;
            case State.Idle: _ = StartFlowAsync(); break;
        }
    }

    private async Task StartFlowAsync()
    {
        if (!Ffmpeg.IsAvailable) { ShowInstallWindow(); return; }
        _state = State.Selecting;
        NotifyUpdated();
        try
        {
            var sel = await RegionSelector.SelectAsync(SelectMode.Area, "Drag to choose what to record · click a window · Space for whole screen");
            if (sel is null || !IsRunning) return;
            if (sel.Width < 16 || sel.Height < 16) { Osd.Show("That area is too small to record"); return; }
            if (Settings.Countdown)
            {
                _state = State.Countdown;
                NotifyUpdated();
                _countdown = new CancellationTokenSource();
                bool go = await RecordingCountdown.RunAsync(sel.X, sel.Y, sel.Width, sel.Height, _countdown.Token);
                _countdown.Dispose();
                _countdown = null;
                if (!go || !IsRunning) return;
            }
            await BeginAsync(sel);
        }
        catch (Exception ex)
        {
            Log.Error("Starting a screen recording failed", ex);
            Osd.Show("Couldn't start recording: " + ex.Message, 4);
        }
        finally
        {
            if (_state is State.Selecting or State.Countdown) _state = State.Idle;
            NotifyUpdated();
        }
    }

    private async Task BeginAsync(ScreenSelection sel)
    {
        var options = new RecorderOptions(Settings.Fps is 15 or 30 or 60 ? Settings.Fps : 30, Settings.ShowCursor,
            Settings.SystemAudio, Settings.Microphone, Settings.MicDeviceId, Settings.MixAudio);
        var s = new RecordingSession(sel.X, sel.Y, sel.Width, sel.Height, options);
        s.Failed += msg => Ctx.Dispatcher.BeginInvoke(() => OnFailed(s, msg));
        _session = s;
        _state = State.Starting;
        try
        {
            var (x, y, w, h) = s.Area;
            _border = new RecordingBorder(x, y, w, h);
            _bar = new RecordingControlBar(x, y, w, h);
            _bar.PauseClicked += () => Run(TogglePause);
            _bar.StopClicked += () => { if (_state == State.Recording) _ = StopAsync(); };
            await Task.Run(s.Start);
            _state = State.Recording;
        }
        catch
        {
            _session = null;
            _state = State.Idle;
            CloseOverlays();
            s.Abort();
            s.DeleteTemp();
            throw;
        }
        _startedAt = DateTime.Now;
        _timer.Start();
        UpdateBadge();
        foreach (var warning in s.Warnings) Osd.Show(warning, 3);
        NotifyUpdated();
    }

    private void OnFailed(RecordingSession s, string message)
    {
        if (_session != s || _state == State.Starting) return; // a failure while starting surfaces through Start()
        Osd.Show($"Recording stopped: {message}", 4);
        _ = StopAsync();
    }

    private void TogglePause()
    {
        if (_session is not { } s) return;
        if (s.IsPaused) s.Resume(); else s.Pause();
        UpdateBadge();
        OnTimer(null, EventArgs.Empty);
    }

    private void OnTimer(object? sender, EventArgs e)
    {
        if (_session is { } s) _bar?.Update(s.Clock.Elapsed, s.IsPaused);
    }

    private void UpdateBadge() =>
        Ctx.Tray.SetBadge(Id, _session is not null, Red, _session?.IsPaused == true ? "Recording paused" : "Recording", priority: 20);

    private void CloseOverlays()
    {
        _timer.Stop();
        _border?.Close();
        _bar?.Close();
        _border = null;
        _bar = null;
    }

    private async Task StopAsync(bool openEditor = true)
    {
        if (_session is not { } s) return;
        _session = null;
        _state = State.Finishing;
        CloseOverlays();
        UpdateBadge();
        NotifyUpdated();
        if (openEditor) Osd.Show("Saving recording…");
        try
        {
            var temp = await s.FinishAsync(null, CancellationToken.None);
            var folder = SaveFolder;
            var name = $"Recording {_startedAt:yyyy-MM-dd HHmmss}";
            var dest = await Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                var d = MediaFiles.Unique(folder, name, ".mp4");
                File.Move(temp, d);
                return d;
            });
            Log.Info($"Saved screen recording {dest}");
            Settings.LastRecording = dest;
            SaveSettings();
            if (openEditor && IsRunning) OpenEditor(dest);
            else Ctx.Tray.Notify("Screen recording saved", dest);
        }
        catch (Exception ex)
        {
            Log.Error("Finishing the screen recording failed", ex);
            var msg = ex.Message.Length > 160 ? ex.Message[..160] + "…" : ex.Message;
            Osd.Show("Recording couldn't be saved: " + msg, 5);
        }
        finally
        {
            s.DeleteTemp();
            _state = State.Idle;
            NotifyUpdated();
        }
    }

    private void OpenEditor(string file)
    {
        if (!File.Exists(file)) { Osd.Show("That recording isn't there any more"); ForgetLast(file); return; }
        var existing = _windows.OfType<RecordingEditorWindow>().FirstOrDefault(w => string.Equals(w.FilePath, file, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) { existing.Activate(); return; }
        var w = new RecordingEditorWindow(file, Settings, ForgetLast);
        Show(w);
    }

    private void ForgetLast(string file)
    {
        if (!string.Equals(Settings.LastRecording, file, StringComparison.OrdinalIgnoreCase)) return;
        Settings.LastRecording = "";
        SaveSettings();
        NotifyUpdated();
    }

    private void Show(Window w)
    {
        _windows.Add(w);
        w.Closed += (_, _) => _windows.Remove(w);
        w.Show();
        w.Activate();
    }

    private void ShowInstallWindow()
    {
        if (_windows.FirstOrDefault(w => w.Tag as string == "install") is { } open) { open.Activate(); return; }
        Window? win = null;
        var prompt = FfmpegUi.InstallPrompt(() =>
        {
            win?.Close();
            _ = StartFlowAsync();
        }, "Screen recording needs FFmpeg, a free video tool. Kitbar can install it from winget (about 100 MB). Recording starts once it's installed.");
        win = new Window
        {
            Title = "Screen recording · Kitbar", Width = 460, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Icon = MediaFiles.Icon(), Tag = "install",
            Content = new Border { Padding = new Thickness(16, 16, 16, 6), Child = prompt },
        };
        Ui.ApplyWindowBackground(win);
        Show(win);
    }

    private static void CleanTemp()
    {
        try
        {
            var root = Path.Combine(Path.GetTempPath(), "Kitbar");
            if (!Directory.Exists(root)) return;
            var cutoff = DateTime.Now.AddDays(-1);
            var dirs = Directory.EnumerateDirectories(root, "rec-*")
                .Concat(Directory.Exists(Path.Combine(root, "exports")) ? Directory.EnumerateDirectories(Path.Combine(root, "exports")) : []);
            foreach (var d in dirs.ToList())
            {
                try { if (Directory.GetLastWriteTime(d) < cutoff) Directory.Delete(d, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            var pasted = Path.Combine(root, "pasted"); // images pasted into media tools
            if (Directory.Exists(pasted))
                foreach (var f in Directory.EnumerateFiles(pasted).Where(f => File.GetLastWriteTime(f) < cutoff).ToList())
                    try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        catch (Exception ex) { Log.Error("Cleaning recorder temp files failed", ex); }
    }

    public IEnumerable<CommandItem> Commands()
    {
        if (_state == State.Recording)
            yield return new CommandItem("Stop recording", "Save the screen recording", _ => Run(Toggle), Boost: 50, Id: "screenRecorder.toggle");
        else
            yield return new CommandItem("Record screen", Settings.Shortcut, _ => Run(Toggle), Id: "screenRecorder.toggle");
    }

    public override FrameworkElement CreateTile()
    {
        var record = Ui.Button("Record screen", () => Run(Toggle), accent: true);
        var name = Ui.Muted("");
        var open = Ui.Button("Open", () => MediaFiles.Open(Settings.LastRecording));
        var edit = Ui.Button("Edit", () => Run(() => OpenEditor(Settings.LastRecording)));
        var folder = Ui.Button("Show in folder", () => MediaFiles.ShowInFolder(Settings.LastRecording));
        var lastRow = Ui.Stack(name, Ui.Wrap(open, edit, folder));
        var hint = Ui.Muted($"{Settings.Shortcut} starts and stops recording.");
        return Bind(Ui.Stack(Ui.Wrap(record), lastRow, hint), () =>
        {
            record.Content = _state switch
            {
                State.Recording => "Stop recording",
                State.Finishing => "Saving…",
                State.Selecting or State.Countdown => "Starting…",
                _ => "Record screen",
            };
            record.IsEnabled = _state is State.Idle or State.Recording or State.Countdown;
            var last = Settings.LastRecording;
            bool has = !string.IsNullOrEmpty(last) && File.Exists(last);
            lastRow.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            name.Text = has ? $"Last: {Path.GetFileName(last)}" : "";
        });
    }

    public override FrameworkElement CreateSettings()
    {
        var hk = new HotkeyBox(Settings.Shortcut);
        hk.HotkeyChanged += s => { Settings.Shortcut = s; SaveAndRestart(); };

        List<AudioDevice> mics = [new("", "Default microphone")];
        try { mics.AddRange(AudioDevices.List(DataFlow.Capture)); }
        catch (Exception ex) { Log.Error("Listing microphones failed", ex); }
        var micCombo = Ui.Combo(mics, mics.FirstOrDefault(m => m.Id == Settings.MicDeviceId) ?? mics[0], m => m.Name,
            m => { Settings.MicDeviceId = m.Id; SaveSettings(); });
        micCombo.MaxWidth = 260;
        micCombo.IsEnabled = Settings.Microphone;

        var folderText = Ui.Muted(SaveFolder);
        var change = Ui.Button("Change…", () =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Save recordings in", InitialDirectory = Directory.Exists(SaveFolder) ? SaveFolder : "" };
            if (dlg.ShowDialog() != true) return;
            Settings.SaveFolder = dlg.FolderName;
            SaveSettings();
            folderText.Text = SaveFolder;
        });
        var reset = Ui.Button("Default", () => { Settings.SaveFolder = ""; SaveSettings(); folderText.Text = SaveFolder; });

        return Ui.Stack(
            Ui.Card(Ui.Stack(
                Ui.Row("Start / stop shortcut", hk),
                Ui.Row("Frame rate", Ui.Combo([15, 30, 60], Settings.Fps, f => $"{f} fps", f => { Settings.Fps = f; SaveSettings(); }),
                    "60 fps needs a fast PC for large areas."),
                Ui.Toggle("Show the mouse pointer", Settings.ShowCursor, v => { Settings.ShowCursor = v; SaveSettings(); }),
                Ui.Toggle("Count down 3-2-1 before recording", Settings.Countdown, v => { Settings.Countdown = v; SaveSettings(); }))),
            Ui.Card(Ui.Stack(
                Ui.Toggle("Record system audio (what you hear)", Settings.SystemAudio, v => { Settings.SystemAudio = v; SaveSettings(); }),
                Ui.Toggle("Record the microphone", Settings.Microphone, v => { Settings.Microphone = v; micCombo.IsEnabled = v; SaveSettings(); }),
                Ui.Row("Microphone", micCombo),
                Ui.Toggle("Mix both into one audio track", Settings.MixAudio, v => { Settings.MixAudio = v; SaveSettings(); }),
                Ui.Muted("When off, system audio and microphone are kept as two separate tracks. Many players only play the first one.")),
                "Audio"),
            Ui.Card(Ui.Stack(
                Ui.Row("Save recordings in", Ui.Horizontal(change, reset)),
                folderText,
                Ui.Row("GIF width (at most)", Ui.Combo([480, 640, 800, 1024, 1280], Settings.GifMaxWidth, w => $"{w} px", w => { Settings.GifMaxWidth = w; SaveSettings(); })),
                Ui.Row("GIF frame rate", Ui.Combo([10, 12, 15], Settings.GifFps, f => $"{f} fps", f => { Settings.GifFps = f; SaveSettings(); }))),
                "Saving"),
            Ui.Card(FfmpegUi.Status(), "FFmpeg"));
    }
}
