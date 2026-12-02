// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Runtime.InteropServices;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Kitbar.Core.Cleanup;

namespace Kitbar.App.Features.Apps;

/// <summary>What one category would clean: the exact files found by the scan (the preview), and nothing else.</summary>
public sealed class CleanerScan
{
    public required CleanCategory Category { get; init; }
    /// <summary>The folders the category looks in (shown to the user).</summary>
    public List<string> Roots { get; } = [];
    internal List<(string Path, long Size)> Files { get; } = [];
    internal DeletionGuard Guard { get; set; } = new([], [], []);
    internal TimeSpan MinAge { get; set; }
    internal bool PruneEmptyFolders { get; set; }
    public long Bytes { get; internal set; }
    public long Count { get; internal set; }
    /// <summary>Can't run (needs administrator, nothing to clean in a safe place…).</summary>
    public bool Unavailable { get; internal set; }
    public string? Note { get; internal set; }
    public bool IsRecycleBin => Category.Id == CleanCategories.RecycleBin;
}

public sealed record CleanerResult(long Freed, int Deleted, int Skipped, int Errors, IReadOnlyDictionary<string, long> FreedByCategory);

/// <summary>Finds and removes junk. Scanning never deletes; cleaning only touches files the scan listed.</summary>
internal static class CleanerEngine
{
    private static string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f, Environment.SpecialFolderOption.DoNotVerify);
    private static string LocalAppData => F(Environment.SpecialFolder.LocalApplicationData);
    private static string WindowsDir => F(Environment.SpecialFolder.Windows);

    private static readonly (string Name, string Process, string UserData)[] Chromium =
    [
        ("Chrome", "chrome", @"Google\Chrome\User Data"),
        ("Chrome Beta", "chrome", @"Google\Chrome Beta\User Data"),
        ("Chrome Dev", "chrome", @"Google\Chrome Dev\User Data"),
        ("Chrome Canary", "chrome", @"Google\Chrome SxS\User Data"),
        ("Edge", "msedge", @"Microsoft\Edge\User Data"),
        ("Edge Beta", "msedge", @"Microsoft\Edge Beta\User Data"),
        ("Edge Dev", "msedge", @"Microsoft\Edge Dev\User Data"),
        ("Brave", "brave", @"BraveSoftware\Brave-Browser\User Data"),
        ("Vivaldi", "vivaldi", @"Vivaldi\User Data"),
        ("Opera", "opera", @"Opera Software\Opera Stable"),
        ("Opera GX", "opera", @"Opera Software\Opera GX Stable"),
    ];

    /// <summary>
    /// A category root must be a real, deep folder that isn't (and doesn't contain) the profile, Windows,
    /// Program Files, AppData or a personal folder. Protects against odd settings such as TEMP=C:\.
    /// </summary>
    private static bool SafeRoot(string? root, IReadOnlyList<string> personal)
    {
        var n = PathRules.Normalize(root);
        if (n is null || PathRules.Depth(n) < 2) return false;
        string?[] structural =
        [
            F(Environment.SpecialFolder.UserProfile), WindowsDir, Path.Combine(WindowsDir, "System32"),
            F(Environment.SpecialFolder.ProgramFiles), F(Environment.SpecialFolder.ProgramFilesX86),
            F(Environment.SpecialFolder.CommonApplicationData), F(Environment.SpecialFolder.ApplicationData), LocalAppData,
        ];
        foreach (var s in structural.Concat(personal))
            if (!string.IsNullOrWhiteSpace(s) && PathRules.IsSameOrInside(s, n)) return false;
        foreach (var p in personal)
            if (PathRules.IsSameOrInside(n, p)) return false;
        try
        {
            var d = new DirectoryInfo(n);
            return d.Exists && !CleanupFs.IsReparsePoint(d);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool LooksLikeTemp(string path) =>
        PathRules.Normalize(path)?.Split('\\').Any(s => s.Equals("Temp", StringComparison.OrdinalIgnoreCase) || s.Equals("Tmp", StringComparison.OrdinalIgnoreCase)) == true;

    public static CleanerScan Scan(CleanCategory category, TimeSpan safetyAge, string? dataDir, CancellationToken ct)
    {
        var scan = new CleanerScan { Category = category, MinAge = category.UsesSafetyAge ? safetyAge : TimeSpan.Zero };
        var personal = CleanupFs.PersonalFolders(dataDir);
        try
        {
            switch (category.Id)
            {
                case CleanCategories.RecycleBin: ScanRecycleBin(scan); return scan;
                case CleanCategories.UserTemp:
                {
                    var temp = (CleanupFs.Expand(Path.GetTempPath()) ?? Path.GetTempPath()).TrimEnd('\\');
                    if (!LooksLikeTemp(temp)) { scan.Unavailable = true; scan.Note = $"Your TEMP folder ({temp}) is in an unusual place, so it is skipped for safety."; return scan; }
                    AddRoots(scan, personal, temp);
                    scan.PruneEmptyFolders = true;
                    break;
                }
                case CleanCategories.WindowsTemp:
                    AddRoots(scan, personal, Path.Combine(WindowsDir, "Temp"));
                    scan.PruneEmptyFolders = true;
                    break;
                case CleanCategories.Thumbnails:
                    AddRoots(scan, personal, Path.Combine(LocalAppData, @"Microsoft\Windows\Explorer"));
                    break;
                case CleanCategories.CrashDumps:
                    AddRoots(scan, personal, Path.Combine(LocalAppData, "CrashDumps"), Path.Combine(LocalAppData, @"Microsoft\Windows\WER"));
                    scan.PruneEmptyFolders = true;
                    break;
                case CleanCategories.Browsers:
                    AddRoots(scan, personal, BrowserCacheFolders(out var running).ToArray());
                    if (running.Count > 0)
                        scan.Note = $"{string.Join(", ", running)} {(running.Count == 1 ? "is" : "are")} running, so part of the cache is in use and will be skipped.";
                    break;
                case CleanCategories.Developer:
                    var home = F(Environment.SpecialFolder.UserProfile);
                    AddRoots(scan, personal,
                        Path.Combine(LocalAppData, "npm-cache"), Path.Combine(F(Environment.SpecialFolder.ApplicationData), "npm-cache"),
                        Path.Combine(LocalAppData, @"pip\Cache"), Path.Combine(LocalAppData, @"NuGet\v3-cache"),
                        Path.Combine(LocalAppData, @"Yarn\Cache"), Path.Combine(home, @".gradle\caches"));
                    scan.PruneEmptyFolders = true;
                    break;
                case CleanCategories.WindowsUpdate:
                    if (!CleanupFs.IsElevated) { scan.Unavailable = true; scan.Note = "Needs administrator — run Kitbar as administrator to clean this."; return scan; }
                    AddRoots(scan, personal, Path.Combine(WindowsDir, @"SoftwareDistribution\Download"),
                        Path.Combine(WindowsDir, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"));
                    scan.PruneEmptyFolders = true;
                    break;
                default:
                    scan.Unavailable = true;
                    return scan;
            }

            scan.Guard = new DeletionGuard(scan.Roots, personal, [], minDepth: 2, expand: CleanupFs.Expand);
            var now = DateTime.UtcNow;
            bool unreadable = false;
            foreach (var root in scan.Roots)
            {
                IEnumerable<FileInfo> files = category.Id == CleanCategories.Thumbnails
                    ? TopLevelFiles(root).Where(f => CleanRules.IsThumbnailCache(f.Name))
                    : CleanupFs.Files(root, ct, () => unreadable = true);
                foreach (var f in files)
                {
                    try
                    {
                        if (!CleanRules.IsOldEnough(f.LastWriteTimeUtc, now, scan.MinAge)) continue;
                        if (scan.Guard.Check(f.FullName) is not null) continue;
                        var len = f.Length;
                        scan.Files.Add((f.FullName, len));
                        scan.Bytes += len;
                        scan.Count++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
            if (unreadable && scan.Count == 0 && category.Id == CleanCategories.WindowsTemp)
                scan.Note = "Windows doesn't let you list this folder without administrator rights.";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Error($"Cleaner scan of {category.Id} failed", ex);
            scan.Note = "Couldn't scan: " + ex.Message;
        }
        return scan;
    }

    private static void AddRoots(CleanerScan scan, IReadOnlyList<string> personal, params string[] roots)
    {
        foreach (var r in roots)
        {
            if (!Directory.Exists(r)) continue;
            var n = PathRules.Normalize(CleanupFs.Expand(r));   // long form: 8.3 names can't alias anything
            if (n is null || PathRules.HasShortNameSegment(n) || !SafeRoot(n, personal)) { Log.Info($"Cleaner skipped unsafe root {r}"); continue; }
            if (!scan.Roots.Contains(n, StringComparer.OrdinalIgnoreCase)) scan.Roots.Add(n);
        }
    }

    private static IEnumerable<FileInfo> TopLevelFiles(string root)
    {
        try
        {
            var d = new DirectoryInfo(root);
            if (!d.Exists || CleanupFs.IsReparsePoint(d)) return [];
            return d.EnumerateFiles("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 })
                .Where(f => !CleanupFs.IsReparsePoint(f)).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Only folders named Cache / Code Cache / GPUCache directly inside a profile, and Firefox's cache2.</summary>
    private static List<string> BrowserCacheFolders(out List<string> running)
    {
        var folders = new List<string>();
        var runningSet = new SortedSet<string>();
        var procs = RunningProcessNames();
        foreach (var (name, process, userData) in Chromium)
        {
            var udd = Path.Combine(LocalAppData, userData);
            if (!Directory.Exists(udd)) continue;
            if (procs.Contains(process)) runningSet.Add(name.Split(' ')[0]);
            var profiles = new List<string> { udd };
            profiles.AddRange(CleanupFs.SubDirs(udd).Select(d => d.FullName));
            foreach (var profile in profiles)
                foreach (var cache in CleanRules.ChromiumCacheFolders)
                {
                    var p = Path.Combine(profile, cache);
                    if (Directory.Exists(p)) folders.Add(p);
                }
        }
        var ff = Path.Combine(LocalAppData, @"Mozilla\Firefox\Profiles");
        if (Directory.Exists(ff))
        {
            if (procs.Contains("firefox")) runningSet.Add("Firefox");
            foreach (var profile in CleanupFs.SubDirs(ff))
            {
                var p = Path.Combine(profile.FullName, CleanRules.FirefoxCacheFolder);
                if (Directory.Exists(p)) folders.Add(p);
            }
        }
        running = runningSet.ToList();
        return folders;
    }

    private static HashSet<string> RunningProcessNames()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
            using (p) { try { set.Add(p.ProcessName); } catch (InvalidOperationException) { } }
        return set;
    }

    private static void ScanRecycleBin(CleanerScan scan)
    {
        var info = new Native.SHQUERYRBINFO { cbSize = Marshal.SizeOf<Native.SHQUERYRBINFO>() };
        int hr = Native.SHQueryRecycleBin(null, ref info);
        if (hr != 0) { scan.Note = "Couldn't read the Recycle Bin."; scan.Unavailable = true; return; }
        scan.Bytes = info.i64Size;
        scan.Count = info.i64NumItems;
        scan.Roots.Add("Recycle Bin (all drives)");
    }

    /// <summary>Removes exactly the files listed by the scans (re-checking each one), then empty folders they leave.</summary>
    public static CleanerResult Clean(IReadOnlyList<CleanerScan> scans, IProgress<double>? progress, Action<string>? status, CancellationToken ct)
    {
        long freed = 0; int deleted = 0, skipped = 0, errors = 0;
        var byCategory = new Dictionary<string, long>();
        long total = Math.Max(1, scans.Where(s => !s.IsRecycleBin).Sum(s => (long)s.Files.Count) + scans.Count(s => s.IsRecycleBin));
        long done = 0;
        foreach (var scan in scans)
        {
            if (scan.Unavailable) continue;
            ct.ThrowIfCancellationRequested();
            status?.Invoke($"Cleaning {scan.Category.Title.ToLowerInvariant()}…");
            long catFreed = 0;
            if (scan.IsRecycleBin)
            {
                if (scan.Count > 0)
                {
                    int hr = 0;
                    CleanupFs.RunSta(() => hr = Native.SHEmptyRecycleBinW(IntPtr.Zero, null,
                        Native.SHERB_NOCONFIRMATION | Native.SHERB_NOPROGRESSUI | Native.SHERB_NOSOUND));
                    var after = new Native.SHQUERYRBINFO { cbSize = Marshal.SizeOf<Native.SHQUERYRBINFO>() };
                    Native.SHQueryRecycleBin(null, ref after);
                    catFreed = Math.Max(0, scan.Bytes - after.i64Size);
                    if (after.i64NumItems > 0) skipped += (int)Math.Min(int.MaxValue, after.i64NumItems);
                    if (hr != 0 && after.i64NumItems == scan.Count) errors++;
                    deleted += (int)Math.Max(0, scan.Count - after.i64NumItems);
                }
                progress?.Report(++done / (double)total);
            }
            else
            {
                // Resolve each root once; a root that now resolves elsewhere (swapped for a link) is left alone.
                var resolved = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                foreach (var root in scan.Roots)
                {
                    var real = CleanupFs.ResolveRoot(root);
                    if (real is null || !PathRules.SamePath(real, root)) { Log.Info($"Cleaner skipped {root}: it resolves to {real ?? "nothing"}"); real = null; }
                    resolved[root] = real;
                }
                foreach (var (path, _) in scan.Files)
                {
                    ct.ThrowIfCancellationRequested();
                    var root = scan.Guard.MatchingRoot(path);
                    if (root is null || resolved.GetValueOrDefault(root) is not { } realRoot) { skipped++; done++; continue; }
                    switch (CleanupFs.SecureDelete(path, directory: false, realRoot, scan.Guard, scan.MinAge, out var n))
                    {
                        case CleanupFs.Outcome.Done: deleted++; catFreed += n; break;
                        case CleanupFs.Outcome.Skipped: skipped++; break;
                        default: errors++; break;
                    }
                    if (++done % 200 == 0) progress?.Report(done / (double)total);
                }
                if (scan.PruneEmptyFolders)
                    foreach (var (root, real) in resolved)
                        if (real is not null) CleanupFs.PruneEmptyDirs(root, real, scan.Guard, scan.MinAge, ct);
            }
            byCategory[scan.Category.Id] = catFreed;
            freed += catFreed;
        }
        progress?.Report(1);
        Log.Info($"Cleaner: freed {freed} bytes, {deleted} deleted, {skipped} skipped, {errors} errors");
        return new CleanerResult(freed, deleted, skipped, errors, byCategory);
    }
}
