// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Kitbar.App.UI;

namespace Kitbar.App.Services;

/// <summary>Result of an FFmpeg run: exit code plus the last lines it printed (for error messages).</summary>
public sealed record FfmpegResult(int ExitCode, string Log)
{
    public bool Ok => ExitCode == 0;

    /// <summary>The most useful line to show a person when the run failed.</summary>
    public string Error
    {
        get
        {
            var lines = Log.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return lines.LastOrDefault(l => l.Contains("rror") || l.Contains("nvalid") || l.Contains("not ")) ??
                   lines.LastOrDefault() ?? $"FFmpeg exited with code {ExitCode}";
        }
    }
}

/// <summary>Finds, installs (via winget) and runs FFmpeg. Never blocks the UI thread.</summary>
public static partial class Ffmpeg
{
    private static string? _cached;

    /// <summary>Raised (on any thread) after FFmpeg was installed.</summary>
    public static event Action? AvailabilityChanged;

    /// <summary>Optional explicit path to ffmpeg.exe, checked first.</summary>
    public static string? CustomPath { get; set; }

    public static bool IsAvailable => Find() is not null;

    public static string? Find()
    {
        if (_cached is not null && File.Exists(_cached)) return _cached;
        _cached = Locate();
        return _cached;
    }

    private static string? Locate()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(CustomPath) && File.Exists(CustomPath)) return CustomPath;

            var local = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
            if (File.Exists(local)) return local;

            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var p = Path.Combine(dir.Trim().Trim('"'), "ffmpeg.exe");
                    if (File.Exists(p)) return p;
                }
                catch (ArgumentException) { }
            }

            var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var link = Path.Combine(appData, "Microsoft", "WinGet", "Links", "ffmpeg.exe");
            if (File.Exists(link)) return link;

            var packages = Path.Combine(appData, "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(packages))
            {
                foreach (var pkg in Directory.EnumerateDirectories(packages, "Gyan.FFmpeg*"))
                {
                    var hit = Directory.EnumerateFiles(pkg, "ffmpeg.exe", SearchOption.AllDirectories)
                        .Where(f => string.Equals(Path.GetFileName(Path.GetDirectoryName(f)), "bin", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(File.GetLastWriteTimeUtc)
                        .FirstOrDefault();
                    if (hit is not null) return hit;
                }
            }
        }
        catch (Exception ex) { Log.Error("Looking for FFmpeg failed", ex); }
        return null;
    }

    /// <summary>Installs FFmpeg with winget (user clicked "Install FFmpeg"). Returns whether it can be found afterwards.</summary>
    public static async Task<bool> InstallWithWingetAsync(IProgress<string>? progress, CancellationToken ct = default)
    {
        progress?.Report("Starting winget…");
        var psi = new ProcessStartInfo("winget.exe",
            "install --id Gyan.FFmpeg -e --accept-source-agreements --accept-package-agreements --disable-interactivity")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        Process p;
        try { p = Process.Start(psi) ?? throw new InvalidOperationException("winget did not start"); }
        catch (Exception ex)
        {
            Log.Error("Starting winget failed", ex);
            progress?.Report("winget isn't available. Install \"App Installer\" from the Microsoft Store, or put ffmpeg.exe on PATH.");
            return false;
        }
        using (p)
        {
            void OnLine(string? line)
            {
                if (string.IsNullOrWhiteSpace(line)) return;
                // winget draws progress bars with \r and block characters; keep the readable tail.
                var text = line.Split('\r').Select(s => s.Trim()).LastOrDefault(s => s.Length > 0 && s.Any(char.IsLetter));
                if (text is null) return;
                Log.Info($"winget: {text}");
                progress?.Report(text.Length > 120 ? text[..120] + "…" : text);
            }
            p.OutputDataReceived += (_, e) => OnLine(e.Data);
            p.ErrorDataReceived += (_, e) => OnLine(e.Data);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            try { await p.WaitForExitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { Kill(p); throw; }
            Log.Info($"winget exited with {p.ExitCode}");
        }
        _cached = null;
        bool ok = Find() is not null;
        progress?.Report(ok ? "FFmpeg is installed." : "winget finished but FFmpeg wasn't found. Try again or restart Kitbar.");
        if (ok) AvailabilityChanged?.Invoke();
        return ok;
    }

    private static ProcessStartInfo Info(string exe, string args) => new(exe, "-hide_banner -y " + args)
    {
        UseShellExecute = false, CreateNoWindow = true,
        RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8,
    };

    private static string Require() => Find() ?? throw new InvalidOperationException("FFmpeg isn't installed.");

    /// <summary>
    /// Runs ffmpeg with <paramref name="args"/> (-hide_banner -y are added). When <paramref name="duration"/> is known,
    /// reports 0..1 progress from "-progress pipe:1". Throws OperationCanceledException when cancelled (the process is killed).
    /// </summary>
    public static async Task<FfmpegResult> RunAsync(string args, TimeSpan? duration = null, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var psi = Info(Require(), "-nostats -progress pipe:1 " + args);
        psi.RedirectStandardOutput = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        Log.Info($"ffmpeg {args}");
        var tail = new Queue<string>();
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("FFmpeg did not start");
        p.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (tail) { tail.Enqueue(e.Data); while (tail.Count > 30) tail.Dequeue(); }
        };
        p.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null || progress is null || duration is not { TotalSeconds: > 0 } d) return;
            // out_time_us / out_time_ms are both microseconds in FFmpeg's progress output.
            if ((e.Data.StartsWith("out_time_us=") || e.Data.StartsWith("out_time_ms=")) &&
                long.TryParse(e.Data[12..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var us))
                progress.Report(Math.Clamp(us / 1_000_000.0 / d.TotalSeconds, 0, 1));
            else if (e.Data == "progress=end") progress.Report(1);
        };
        p.BeginErrorReadLine();
        p.BeginOutputReadLine();
        try { await p.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { Kill(p); throw; }
        string log;
        lock (tail) log = string.Join('\n', tail);
        if (p.ExitCode != 0) Log.Error($"ffmpeg exited with {p.ExitCode}: {log}");
        return new FfmpegResult(p.ExitCode, log);
    }

    /// <summary>Starts ffmpeg with stdin redirected (for piping raw frames). Stderr is drained into <paramref name="stderrLine"/>.</summary>
    public static Process StartRaw(string args, Action<string>? stderrLine = null)
    {
        var psi = Info(Require(), args);
        psi.RedirectStandardInput = true;
        Log.Info($"ffmpeg {args}");
        var p = Process.Start(psi) ?? throw new InvalidOperationException("FFmpeg did not start");
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderrLine?.Invoke(e.Data); };
        p.BeginErrorReadLine();
        return p;
    }

    /// <summary>Reads the duration FFmpeg prints for an input file.</summary>
    public static async Task<TimeSpan?> ProbeDurationAsync(string file, CancellationToken ct = default)
    {
        if (Find() is not { } exe) return null;
        var psi = new ProcessStartInfo(exe, $"-hide_banner -i {Quote(file)}")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8,
        };
        using var p = Process.Start(psi);
        if (p is null) return null;
        var text = await p.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
        try { await p.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { Kill(p); throw; }
        var m = DurationRx().Match(text);
        if (!m.Success) return null;
        return new TimeSpan(0, int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), 0) +
               TimeSpan.FromSeconds(double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
    }

    [GeneratedRegex(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)")]
    private static partial Regex DurationRx();

    /// <summary>Quotes a path for an FFmpeg command line.</summary>
    public static string Quote(string path) => "\"" + path + "\"";

    /// <summary>Seconds formatted for -ss / -to / -t.</summary>
    public static string Seconds(double s) => Math.Max(0, s).ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Filter graph for a good-looking GIF: palettegen + paletteuse on the same frames.</summary>
    public static string GifFilter(int fps, int? maxWidth) =>
        $"fps={fps}," +
        (maxWidth is int w and > 0 ? $"scale='min({w},iw)':-1:flags=lanczos," : "") +
        "split[a][b];[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=5:diff_mode=rectangle";

    public static void Kill(Process p)
    {
        try
        {
            if (!p.HasExited)
            {
                p.Kill(entireProcessTree: true);
                p.WaitForExit(3000); // release the output file before callers try to delete it
            }
        }
        catch (Exception ex) { Log.Error("Stopping ffmpeg failed", ex); }
    }
}

/// <summary>"Install FFmpeg" prompt shared by the recorder and media tools. Hides itself once FFmpeg is available.</summary>
public static class FfmpegUi
{
    private static Task<bool>? _install;

    public const string Explanation = "This needs FFmpeg, a free video tool. Kitbar can install it from winget (about 100 MB).";

    /// <param name="installed">Called on the UI thread after a successful install.</param>
    public static FrameworkElement InstallPrompt(Action? installed = null, string? explanation = null)
    {
        var status = Ui.Muted("");
        status.Visibility = Visibility.Collapsed;
        Button? button = null;
        button = Ui.Button("Install FFmpeg", async () =>
        {
            button!.IsEnabled = false;
            status.Visibility = Visibility.Visible;
            var ok = await InstallAsync(new Progress<string>(s => status.Text = s));
            button.IsEnabled = true;
            if (ok) installed?.Invoke();
        }, accent: true);
        var card = Ui.Card(Ui.Stack(Ui.Label(explanation ?? Explanation), Ui.Spacer(6), Ui.Wrap(button), status));
        void Refresh() => card.Visibility = Ffmpeg.IsAvailable ? Visibility.Collapsed : Visibility.Visible;
        void OnChanged() => card.Dispatcher.BeginInvoke(Refresh);
        card.Loaded += (_, _) => { Ffmpeg.AvailabilityChanged -= OnChanged; Ffmpeg.AvailabilityChanged += OnChanged; Refresh(); };
        card.Unloaded += (_, _) => Ffmpeg.AvailabilityChanged -= OnChanged;
        Refresh();
        return card;
    }

    /// <summary>One install at a time, even when several prompts are on screen.</summary>
    public static async Task<bool> InstallAsync(IProgress<string>? progress)
    {
        if (_install is { IsCompleted: false } running) { progress?.Report("Installing…"); return await running; }
        _install = Task.Run(() => Ffmpeg.InstallWithWingetAsync(progress));
        try { return await _install; }
        catch (Exception ex) { Log.Error("Installing FFmpeg failed", ex); progress?.Report("Install failed: " + ex.Message); return false; }
    }

    /// <summary>One-line FFmpeg status for settings pages, with the install button when it's missing.</summary>
    public static FrameworkElement Status()
    {
        var line = Ui.Muted("");
        void Refresh() => line.Text = Ffmpeg.Find() is { } p ? $"FFmpeg: {p}" : "FFmpeg: not installed";
        void OnChanged() => line.Dispatcher.BeginInvoke(Refresh);
        line.Loaded += (_, _) => { Ffmpeg.AvailabilityChanged -= OnChanged; Ffmpeg.AvailabilityChanged += OnChanged; Refresh(); };
        line.Unloaded += (_, _) => Ffmpeg.AvailabilityChanged -= OnChanged;
        Refresh();
        return Ui.Stack(line, InstallPrompt());
    }
}
