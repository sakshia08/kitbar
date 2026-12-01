// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Kitbar.App.Services;
using Drawing = System.Drawing;

namespace Kitbar.App.Features.Island.Downloads;

/// <summary>Finds in-progress downloads (browser partial files) and notices when they finish. Runs off the UI thread.</summary>
internal static class DownloadScanner
{
    private static readonly string[] BrowserPartials = [".crdownload", ".part", ".partial", ".download", ".opdownload"];
    /// <summary>A partial file that hasn't grown for this long is paused or abandoned: no longer shown.</summary>
    public static readonly TimeSpan Stale = TimeSpan.FromSeconds(90);

    public sealed record Partial(string Path, string DisplayName, bool IsTemp)
    {
        public long Size { get; set; }
        public DateTime LastGrowth { get; set; }
        /// <summary>.tmp files only count once we saw them grow.</summary>
        public bool Confirmed { get; set; }
        public bool IsActive(DateTime nowUtc) => Confirmed && nowUtc - LastGrowth < Stale;
    }

    /// <param name="RecentKey">Fingerprint of the files written in the last seconds, to notice new or finished files.</param>
    public sealed record Result(Dictionary<string, Partial> Partials, List<string> Completed, string RecentKey);

    public static bool IsPartialName(string name)
    {
        var ext = Path.GetExtension(name);
        return ext.Equals(".tmp", StringComparison.OrdinalIgnoreCase) || BrowserPartials.Any(p => p.Equals(ext, StringComparison.OrdinalIgnoreCase));
    }

    public static Result Scan(string folder, Dictionary<string, Partial> previous)
    {
        var now = DateTime.UtcNow;
        var next = new Dictionary<string, Partial>(StringComparer.OrdinalIgnoreCase);
        var completed = new List<string>();
        var recentFiles = new List<FileInfo>();
        if (!Directory.Exists(folder)) return new(next, completed, "");

        foreach (var f in new DirectoryInfo(folder).EnumerateFiles())
        {
            FileAttributes attrs;
            try { attrs = f.Attributes; } catch (IOException) { continue; }
            if ((attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
            if (!IsPartialName(f.Name))
            {
                if (now - f.LastWriteTimeUtc < TimeSpan.FromSeconds(15) || now - f.CreationTimeUtc < TimeSpan.FromSeconds(15))
                    recentFiles.Add(f);
                continue;
            }

            long size;
            DateTime written;
            // The directory listing has stale sizes for files still open for writing: ask the file itself.
            try { f.Refresh(); size = f.Length; written = f.LastWriteTimeUtc; }
            catch (IOException) { continue; }

            bool isTemp = f.Extension.Equals(".tmp", StringComparison.OrdinalIgnoreCase);
            if (previous.TryGetValue(f.FullName, out var p))
            {
                if (size != p.Size) { p.LastGrowth = now; p.Confirmed = true; }
                p.Size = size;
                next[f.FullName] = p;
            }
            else
            {
                // A browser partial seen for the first time counts if it was written recently;
                // a .tmp has to grow between two scans first.
                var lastGrowth = written > now ? now : written;
                if (now - lastGrowth >= Stale && isTemp) continue;
                next[f.FullName] = new Partial(f.FullName, DisplayName(f.Name), isTemp)
                {
                    Size = size, LastGrowth = lastGrowth, Confirmed = !isTemp,
                };
            }
        }

        // Forget long-dead .tmp files so they don't keep the poll alive.
        foreach (var key in next.Where(kv => kv.Value.IsTemp && now - kv.Value.LastGrowth >= Stale).Select(kv => kv.Key).ToList())
            next.Remove(key);

        foreach (var (path, p) in previous)
        {
            if (next.ContainsKey(path) || !p.IsActive(now)) continue;
            // Gone: renamed to its final name (finished) or deleted (cancelled).
            var finalPath = Path.Combine(folder, Path.GetFileNameWithoutExtension(path));
            if (!p.IsTemp && TryLength(finalPath) is long len && len > 0)
            {
                completed.Add(Path.GetFileName(finalPath));
                continue;
            }
            // "Unconfirmed 12345.crdownload", .tmp…: the final name is unknown, take the file that just appeared with about that size.
            var match = recentFiles
                .Where(r => { var l = TryLength(r.FullName); return l is > 0 && l >= p.Size * 0.9; })
                .OrderByDescending(r => r.LastWriteTimeUtc)
                .FirstOrDefault();
            if (match is not null) completed.Add(match.Name);
        }
        // Names only: a file growing under its final name must not rebuild the list (and lose clicks) every scan.
        var recentKey = string.Join("|", recentFiles.Select(r => r.Name).Order(StringComparer.Ordinal));
        return new(next, completed, recentKey);
    }

    private static long? TryLength(string path)
    {
        try { var f = new FileInfo(path); return f.Exists ? f.Length : null; }
        catch (Exception) { return null; }
    }

    /// <summary>"setup.exe.crdownload" → "setup.exe"; "Unconfirmed 123.crdownload" → "Download".</summary>
    private static string DisplayName(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        if (name.StartsWith("Unconfirmed ", StringComparison.OrdinalIgnoreCase) || name.Length == 0) return "Download";
        return name;
    }
}

/// <summary>Listing, icons and shell actions for the Downloads section.</summary>
internal static class DownloadFiles
{
    public sealed record Entry(string Path, string Name, long Size, DateTime Time, BitmapSource? Icon);

    private static readonly ConcurrentDictionary<string, BitmapSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> PerFileIcons = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".ico", ".lnk", ".url", ".msi", ".appref-ms", ".cur", ".ani" };

    public static string DefaultDownloadsFolder()
    {
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        try
        {
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var ptr) == 0)
            {
                try { if (Marshal.PtrToStringUni(ptr) is { Length: > 0 } path) return path; }
                finally { Marshal.FreeCoTaskMem(ptr); }
            }
        }
        catch (Exception ex) { Log.Error("Island downloads: SHGetKnownFolderPath failed", ex); }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    /// <summary>Newest finished files in <paramref name="folder"/> (call off the UI thread: touches the disk and extracts icons).</summary>
    public static List<Entry> Recent(string folder, int count, TimeSpan within)
    {
        if (!Directory.Exists(folder)) return [];
        var since = DateTime.UtcNow - within;
        var files = new List<(FileInfo File, DateTime Time)>();
        foreach (var f in new DirectoryInfo(folder).EnumerateFiles())
        {
            try
            {
                if ((f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                if (DownloadScanner.IsPartialName(f.Name) || f.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var time = f.CreationTimeUtc > f.LastWriteTimeUtc ? f.CreationTimeUtc : f.LastWriteTimeUtc;
                if (time >= since) files.Add((f, time));
            }
            catch (IOException) { }
        }
        return files.OrderByDescending(x => x.Time).Take(count)
            .Select(x => new Entry(x.File.FullName, x.File.Name, SafeLength(x.File), x.Time.ToLocalTime(), IconFor(x.File.FullName)))
            .ToList();
    }

    private static long SafeLength(FileInfo f) { try { return f.Length; } catch (IOException) { return 0; } }

    private static BitmapSource? IconFor(string path)
    {
        var ext = Path.GetExtension(path);
        var key = PerFileIcons.Contains(ext) || ext.Length == 0 ? path : ext;
        return IconCache.GetOrAdd(key, _ =>
        {
            try
            {
                using var icon = Drawing.Icon.ExtractAssociatedIcon(path);
                if (icon is null) return null;
                var source = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            catch (Exception) { return null; }
        });
    }

    public static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Log.Error($"Island downloads: can't open {path}", ex); UI.Osd.Show($"Can't open: {ex.Message}"); }
    }

    public static void ShowInFolder(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true })?.Dispose();

    public static void CopyToClipboard(string path)
    {
        var list = new StringCollection { path };
        ClipboardMonitor.Retry(() => System.Windows.Clipboard.SetFileDropList(list));
        UI.Osd.Show($"📋 {Path.GetFileName(path)} copied");
    }

    /// <summary>Moves the file to the Recycle Bin. Returns true when it is gone.</summary>
    public static bool Recycle(string path)
    {
        if (!File.Exists(path)) return true;
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        catch (OperationCanceledException) { return false; }
        return !File.Exists(path);
    }

    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.##} GB",
    };

    public static string Age(DateTime local)
    {
        var d = DateTime.Now - local;
        if (d < TimeSpan.FromMinutes(1)) return "just now";
        if (d < TimeSpan.FromHours(1)) return $"{(int)d.TotalMinutes} min ago";
        if (local.Date == DateTime.Today) return $"{(int)d.TotalHours} h ago";
        if (local.Date == DateTime.Today.AddDays(-1)) return $"yesterday {local:t}";
        return $"{local:ddd} {local:t}";
    }

    /// <summary>Shortens a file name for the pill, keeping its extension ("very-long-na….zip").</summary>
    public static string ShortName(string name, int max)
    {
        if (name.Length <= max) return name;
        var ext = Path.GetExtension(name);
        if (ext.Length > 6 || ext.Length >= max - 4) return name[..(max - 1)] + "…";
        return name[..(max - 1 - ext.Length)] + "…" + ext;
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
}
