// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Kitbar.App.Services;
using Kitbar.App.UI;

namespace Kitbar.App.Features.MediaTools;

/// <summary>What a running job can report back.</summary>
public sealed class JobContext(IProgress<double> progress, Action<string> status, CancellationToken token)
{
    public IProgress<double> Progress { get; } = progress;
    public CancellationToken Token { get; } = token;
    /// <summary>Sets the status line (any thread).</summary>
    public void Status(string text) => status(text);
}

/// <summary>Progress bar + status line + Cancel for one background job at a time. Errors show inline and are logged.</summary>
public sealed class JobPanel : StackPanel
{
    private static readonly Brush ErrorBrush = Frozen(Color.FromRgb(0xD1, 0x34, 0x38));
    private readonly ProgressBar _bar = new() { Height = 6, Minimum = 0, Maximum = 1, Margin = new Thickness(0, 4, 0, 4) };
    private readonly TextBlock _status = Ui.Muted("");
    private readonly Button _cancel;
    private CancellationTokenSource? _cts;

    public bool IsBusy => _cts is not null;
    public event Action<bool>? BusyChanged;

    public JobPanel()
    {
        _cancel = Ui.Button("Cancel", () => _cts?.Cancel());
        _cancel.Margin = new Thickness(8, 0, 0, 0);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _bar.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(_bar);
        Grid.SetColumn(_cancel, 1);
        grid.Children.Add(_cancel);
        Children.Add(grid);
        Children.Add(_status);
        _status.TextWrapping = TextWrapping.Wrap;
        SetIdle();
        _bar.Visibility = Visibility.Collapsed;
        _status.Visibility = Visibility.Collapsed;
    }

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    private void SetIdle()
    {
        _cancel.Visibility = Visibility.Collapsed;
        _bar.IsIndeterminate = false;
    }

    /// <summary>Shows a message without running anything.</summary>
    public void Show(string message, bool error = false)
    {
        _status.Visibility = Visibility.Visible;
        _status.Text = message;
        if (error) _status.Foreground = ErrorBrush; else _status.SetResourceReference(TextBlock.ForegroundProperty, Theme.Muted);
    }

    /// <summary>Runs <paramref name="job"/> on the thread pool; its returned text becomes the final status.</summary>
    public async Task<bool> RunAsync(string startText, Func<JobContext, Task<string?>> job)
    {
        if (IsBusy) return false;
        _cts = new CancellationTokenSource();
        BusyChanged?.Invoke(true);
        _bar.Visibility = Visibility.Visible;
        _bar.Value = 0;
        _bar.IsIndeterminate = true;
        _cancel.Visibility = Visibility.Visible;
        Show(startText);
        var progress = new Progress<double>(v => { _bar.IsIndeterminate = false; _bar.Value = v; });
        var ctx = new JobContext(progress, s => Dispatcher.BeginInvoke(() => Show(s)), _cts.Token);
        var token = _cts.Token;
        bool ok = false;
        var sw = Stopwatch.StartNew();
        try
        {
            var result = await Task.Run(() => job(ctx), token);
            _bar.IsIndeterminate = false;
            _bar.Value = 1;
            Show(result ?? $"Done in {sw.Elapsed.TotalSeconds:0.#} s.");
            ok = true;
        }
        catch (OperationCanceledException)
        {
            _bar.Visibility = Visibility.Collapsed;
            Show("Cancelled.");
        }
        catch (Exception ex)
        {
            Log.Error($"Media job failed ({startText})", ex);
            _bar.Visibility = Visibility.Collapsed;
            Show(ex.Message, error: true);
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            SetIdle();
            BusyChanged?.Invoke(false);
        }
        return ok;
    }

    public void Cancel() => _cts?.Cancel();
}

/// <summary>Small file helpers shared by the media features.</summary>
public static class MediaFiles
{
    /// <summary>"dir\name.ext", or "dir\name 2.ext", "name 3.ext"… when taken.</summary>
    public static string Unique(string dir, string name, string ext)
    {
        var path = Path.Combine(dir, name + ext);
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(dir, $"{name} {i}{ext}");
        return path;
    }

    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.##} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B",
    };

    public static void ShowInFolder(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Show in folder failed", ex); }
    }

    public static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Opening file failed", ex); Osd.Show("Couldn't open the file"); }
    }

    public static bool CopyToClipboard(params string[] paths)
    {
        var list = new System.Collections.Specialized.StringCollection();
        list.AddRange(paths);
        return ClipboardMonitor.Retry(() => System.Windows.Clipboard.SetFileDropList(list));
    }

    public static System.Windows.Media.Imaging.BitmapFrame Icon() =>
        System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/kitbar.ico"));
}
