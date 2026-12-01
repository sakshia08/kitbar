// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Text;
using Kitbar.App.Services;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using static Kitbar.App.Features.Recorder.RecorderNative;

namespace Kitbar.App.Features.Recorder;

internal sealed record RecorderOptions(int Fps, bool Cursor, bool SystemAudio, bool Microphone, string MicDeviceId, bool MixAudio);

/// <summary>Recording time that stands still while paused. Starts with the first video frame.</summary>
internal sealed class RecordingClock
{
    private readonly Stopwatch _sw = new();
    private readonly object _gate = new();

    public bool Started { get; private set; }
    public bool Paused { get; private set; }
    public TimeSpan Elapsed => _sw.Elapsed;

    public void Start() { lock (_gate) { Started = true; if (!Paused) _sw.Start(); } }
    public void Pause() { lock (_gate) { Paused = true; _sw.Stop(); } }
    public void Resume() { lock (_gate) { Paused = false; if (Started) _sw.Start(); } }
}

/// <summary>
/// One WASAPI capture written to a WAV. Silence is inserted where the device delivered nothing
/// (loopback capture is quiet while no app plays sound) so the track stays in step with the video.
/// </summary>
internal sealed class AudioTrack : IDisposable
{
    private readonly WasapiCapture _capture;
    private readonly WaveFileWriter _writer;
    private readonly RecordingClock _clock;
    private readonly object _gate = new();
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _bytes;
    private bool _closed;

    public string FilePath { get; }
    public string Name { get; }

    public AudioTrack(WasapiCapture capture, string path, string name, RecordingClock clock)
    {
        _capture = capture;
        _clock = clock;
        FilePath = path;
        Name = name;
        _writer = new WaveFileWriter(path, capture.WaveFormat);
        capture.DataAvailable += OnData;
        capture.RecordingStopped += (_, e) =>
        {
            if (e.Exception is not null) Log.Error($"{name} capture stopped", e.Exception);
            _stopped.TrySetResult();
        };
    }

    public void Start() => _capture.StartRecording();

    private void OnData(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0) return;
        lock (_gate)
        {
            if (_closed || !_clock.Started || _clock.Paused) return;
            try
            {
                var incoming = (double)e.BytesRecorded / _writer.WaveFormat.AverageBytesPerSecond;
                PadTo(_clock.Elapsed.TotalSeconds - incoming, tolerance: 0.12);
                _writer.Write(e.Buffer, 0, e.BytesRecorded);
                _bytes += e.BytesRecorded;
            }
            catch (Exception ex) { Log.Error($"Writing {Name} failed", ex); _closed = true; }
        }
    }

    private void PadTo(double seconds, double tolerance)
    {
        var fmt = _writer.WaveFormat;
        long target = (long)(seconds * fmt.AverageBytesPerSecond);
        target -= target % fmt.BlockAlign;
        long gap = target - _bytes;
        if (gap <= 0 || gap < tolerance * fmt.AverageBytesPerSecond) return;
        var zeros = new byte[fmt.BlockAlign * 4096];
        while (gap > 0)
        {
            int n = (int)Math.Min(gap, zeros.Length);
            _writer.Write(zeros, 0, n);
            _bytes += n;
            gap -= n;
        }
    }

    /// <summary>Stops capturing and pads the file with silence to <paramref name="length"/>.</summary>
    public async Task StopAsync(TimeSpan length)
    {
        try { _capture.StopRecording(); }
        catch (Exception ex) { Log.Error($"Stopping {Name} failed", ex); }
        await Task.WhenAny(_stopped.Task, Task.Delay(3000)).ConfigureAwait(false);
        lock (_gate)
        {
            if (_closed && _bytes == 0) { _writer.Dispose(); return; }
            try { if (!_closed) PadTo(length.TotalSeconds, 0); }
            catch (Exception ex) { Log.Error($"Finishing {Name} failed", ex); }
            _closed = true;
            _writer.Dispose();
        }
    }

    public void Dispose()
    {
        lock (_gate) { _closed = true; _writer.Dispose(); }
        try { _capture.Dispose(); } catch (Exception ex) { Log.Error($"Disposing {Name} failed", ex); }
    }
}

/// <summary>
/// Records a screen rectangle: GDI BitBlt into a DIB section on a dedicated thread, raw BGRA frames piped to
/// ffmpeg (H.264 in a crash-tolerant MKV), WASAPI audio to WAVs; <see cref="FinishAsync"/> muxes it all into an MP4.
/// </summary>
internal sealed class RecordingSession
{
    private readonly int _x, _y, _w, _h;
    private readonly RecorderOptions _o;
    private readonly RecordingClock _clock = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly List<AudioTrack> _tracks = [];
    private readonly Queue<string> _ffmpegLog = new();
    private readonly Dictionary<IntPtr, (int X, int Y)> _hotspots = [];
    private Process? _ffmpeg;
    private Thread? _thread;
    private volatile bool _stop;
    private long _frames;

    public string TempDir { get; } = Path.Combine(Path.GetTempPath(), "Kitbar", "rec-" + Guid.NewGuid().ToString("N")[..8]);
    private string VideoPath => Path.Combine(TempDir, "video.mkv");

    public RecordingClock Clock => _clock;
    public bool IsPaused => _clock.Paused;
    public bool HasFailed { get; private set; }
    public List<string> Warnings { get; } = [];
    public (int X, int Y, int W, int H) Area => (_x, _y, _w, _h);

    /// <summary>Raised on the capture thread when recording broke (e.g. ffmpeg quit).</summary>
    public event Action<string>? Failed;

    public RecordingSession(int x, int y, int w, int h, RecorderOptions options)
    {
        _x = x; _y = y;
        _w = Math.Max(2, w & ~1); // H.264 / yuv420p want even sizes
        _h = Math.Max(2, h & ~1);
        _o = options;
    }

    /// <summary>Starts ffmpeg, the audio captures and the capture thread. Call off the UI thread (WASAPI wants MTA).</summary>
    public void Start()
    {
        Directory.CreateDirectory(TempDir);
        _ffmpeg = Ffmpeg.StartRaw(
            $"-f rawvideo -pix_fmt bgra -s {_w}x{_h} -framerate {_o.Fps} -i - " +
            $"-c:v libx264 -preset veryfast -crf 23 -pix_fmt yuv420p -f matroska {Ffmpeg.Quote(VideoPath)}",
            line => { lock (_ffmpegLog) { _ffmpegLog.Enqueue(line); while (_ffmpegLog.Count > 20) _ffmpegLog.Dequeue(); } });

        if (_o.SystemAudio) AddTrack("System audio", "system.wav", () => new WasapiLoopbackCapture());
        if (_o.Microphone) AddTrack("Microphone", "mic.wav", () => new WasapiCapture(MicDevice()));
        foreach (var t in _tracks.ToList())
        {
            try { t.Start(); }
            catch (Exception ex)
            {
                Log.Error($"Starting {t.Name} failed", ex);
                Warnings.Add($"{t.Name} couldn't be recorded.");
                t.Dispose();
                _tracks.Remove(t);
            }
        }

        _thread = new Thread(CaptureLoop) { IsBackground = true, Name = "Kitbar screen capture", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private MMDevice MicDevice()
    {
        using var e = new MMDeviceEnumerator();
        if (!string.IsNullOrEmpty(_o.MicDeviceId))
        {
            try { return e.GetDevice(_o.MicDeviceId); }
            catch (Exception ex) { Log.Error("Chosen microphone not found, using the default", ex); }
        }
        return e.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
    }

    private void AddTrack(string name, string file, Func<WasapiCapture> create)
    {
        try { _tracks.Add(new AudioTrack(create(), Path.Combine(TempDir, file), name, _clock)); }
        catch (Exception ex)
        {
            Log.Error($"{name} unavailable", ex);
            Warnings.Add($"{name} couldn't be recorded.");
        }
    }

    public void Pause() { _clock.Pause(); _wake.Set(); }
    public void Resume() { _clock.Resume(); _wake.Set(); }

    private unsafe void CaptureLoop()
    {
        timeBeginPeriod(1);
        IntPtr screen = IntPtr.Zero, mem = IntPtr.Zero, bmp = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            screen = GetDC(IntPtr.Zero);
            mem = CreateCompatibleDC(screen);
            var bi = new BITMAPINFOHEADER
            {
                biSize = sizeof(BITMAPINFOHEADER), biWidth = _w, biHeight = -_h, // negative: top-down rows
                biPlanes = 1, biBitCount = 32, biCompression = 0, biSizeImage = _w * _h * 4,
            };
            bmp = CreateDIBSection(screen, ref bi, 0, out var bits, IntPtr.Zero, 0);
            if (bmp == IntPtr.Zero || bits == IntPtr.Zero) throw new InvalidOperationException("Couldn't create the capture bitmap.");
            old = SelectObject(mem, bmp);

            var stdin = _ffmpeg!.StandardInput.BaseStream;
            int size = _w * _h * 4;
            int fps = _o.Fps;
            bool first = true;
            while (!_stop)
            {
                if (_clock.Paused) { _wake.WaitOne(100); continue; }
                long due = 1;
                if (!first)
                {
                    due = (long)(_clock.Elapsed.TotalSeconds * fps) + 1; // frames whose time has come
                    if (due <= _frames)
                    {
                        var wait = TimeSpan.FromSeconds((double)_frames / fps) - _clock.Elapsed;
                        if (wait > TimeSpan.Zero) _wake.WaitOne(wait);
                        continue;
                    }
                }

                BitBlt(mem, 0, 0, _w, _h, screen, _x, _y, SRCCOPY | CAPTUREBLT);
                if (_o.Cursor) DrawCursor(mem);
                GdiFlush();
                if (first) { _clock.Start(); first = false; }

                // Behind schedule (slow capture or a busy encoder): repeat this frame so the video keeps wall-clock time.
                long copies = Math.Min(due - _frames, fps * 2L);
                var span = new ReadOnlySpan<byte>((void*)bits, size);
                for (long i = 0; i < copies && !_stop; i++)
                {
                    stdin.Write(span);
                    _frames++;
                }
            }
            stdin.Flush();
        }
        catch (Exception ex)
        {
            if (!_stop)
            {
                HasFailed = true;
                Log.Error($"Screen capture stopped. FFmpeg said: {FfmpegTail()}", ex);
                _clock.Pause();
                Failed?.Invoke(_ffmpeg is { HasExited: true } ? "FFmpeg quit unexpectedly" : ex.Message);
            }
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(mem, old);
            if (bmp != IntPtr.Zero) DeleteObject(bmp);
            if (mem != IntPtr.Zero) DeleteDC(mem);
            if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
            timeEndPeriod(1);
        }
    }

    private void DrawCursor(IntPtr dc)
    {
        var ci = new CURSORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || (ci.flags & CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero) return;
        if (!_hotspots.TryGetValue(ci.hCursor, out var hot))
        {
            if (GetIconInfo(ci.hCursor, out var ii))
            {
                hot = (ii.xHotspot, ii.yHotspot);
                if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
                if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
            }
            _hotspots[ci.hCursor] = hot;
        }
        int x = ci.pt.X - hot.X - _x, y = ci.pt.Y - hot.Y - _y;
        if (x >= _w || y >= _h || x < -256 || y < -256) return;
        DrawIconEx(dc, x, y, ci.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
    }

    private string FfmpegTail() { lock (_ffmpegLog) return string.Join(" | ", _ffmpegLog); }

    /// <summary>Stops the capture thread (and with it all GDI use). Safe to call more than once.</summary>
    public void StopCapture()
    {
        _stop = true;
        _wake.Set();
        if (_thread is { } t && t != Thread.CurrentThread && !t.Join(TimeSpan.FromSeconds(3)))
            Log.Error("Capture thread didn't stop in time");
        _clock.Pause();
    }

    /// <summary>Finishes encoding, stops audio and muxes everything into an MP4 in <see cref="TempDir"/>.</summary>
    public async Task<string> FinishAsync(IProgress<double>? progress, CancellationToken ct)
    {
        await Task.Run(() =>
        {
            StopCapture();
            // A busy encoder can hold the capture thread in a pipe write; let it drain before closing the pipe.
            _thread?.Join(TimeSpan.FromSeconds(60));
        }, ct).ConfigureAwait(false);
        var length = TimeSpan.FromSeconds((double)Interlocked.Read(ref _frames) / _o.Fps);

        if (_ffmpeg is { } p)
        {
            try { p.StandardInput.Close(); } catch (Exception ex) { Log.Error("Closing ffmpeg input failed", ex); }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            try { await p.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { Ffmpeg.Kill(p); if (ct.IsCancellationRequested) throw; }
            if (p.HasExited && p.ExitCode != 0) Log.Error($"Recording ffmpeg exited with {p.ExitCode}: {FfmpegTail()}");
            p.Dispose();
            _ffmpeg = null;
        }
        foreach (var t in _tracks) await t.StopAsync(length).ConfigureAwait(false);
        foreach (var t in _tracks) t.Dispose();

        if (!File.Exists(VideoPath) || new FileInfo(VideoPath).Length < 1024 || _frames == 0)
            throw new InvalidOperationException("Nothing was recorded. " + FfmpegTail());

        var tracks = _tracks.Where(t => File.Exists(t.FilePath) && new FileInfo(t.FilePath).Length > 100).ToList();
        var output = Path.Combine(TempDir, "recording.mp4");
        var args = new StringBuilder($"-i {Ffmpeg.Quote(VideoPath)}");
        foreach (var t in tracks) args.Append($" -i {Ffmpeg.Quote(t.FilePath)}");
        if (tracks.Count == 0)
            args.Append(" -map 0:v -c:v copy");
        else if (tracks.Count == 2 && _o.MixAudio)
            // amix divides by the input count; volume=2 restores the original loudness (works on old and new FFmpeg).
            args.Append(" -filter_complex \"[1:a][2:a]amix=inputs=2:duration=longest:dropout_transition=0,volume=2[a]\"" +
                        " -map 0:v -map \"[a]\" -c:v copy -c:a aac -b:a 192k");
        else
        {
            args.Append(" -map 0:v");
            for (int i = 0; i < tracks.Count; i++) args.Append($" -map {i + 1}:a");
            args.Append(" -c:v copy -c:a aac -b:a 160k");
            for (int i = 0; i < tracks.Count; i++) args.Append($" -metadata:s:a:{i} title=\"{tracks[i].Name}\"");
        }
        args.Append($" -movflags +faststart {Ffmpeg.Quote(output)}");
        var r = await Ffmpeg.RunAsync(args.ToString(), length, progress, ct).ConfigureAwait(false);
        if (!r.Ok) throw new InvalidOperationException("Saving the recording failed: " + r.Error);
        return output;
    }

    /// <summary>Stops everything without saving (used when the app quits mid-recording or after a failure).</summary>
    public void Abort()
    {
        StopCapture();
        if (_ffmpeg is { } p) { Ffmpeg.Kill(p); p.Dispose(); _ffmpeg = null; }
        foreach (var t in _tracks) t.Dispose();
        _tracks.Clear();
    }

    public void DeleteTemp()
    {
        try { if (Directory.Exists(TempDir)) Directory.Delete(TempDir, recursive: true); }
        catch (Exception ex) { Log.Error("Removing recording temp files failed", ex); }
    }
}
