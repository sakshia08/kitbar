// SPDX-License-Identifier: GPL-3.0-or-later
namespace Kitbar.Core.Cleanup;

public enum CleanSchedule { Off, Weekly, Monthly }

/// <param name="UsesSafetyAge">Only files older than the safety age are removed (temp folders other apps may still be using).</param>
/// <param name="Schedulable">May run unattended on the schedule. The Recycle Bin never does: it is the user's own undo.</param>
public sealed record CleanCategory(
    string Id, string Title, string Description,
    bool DefaultSelected, bool UsesSafetyAge, bool Schedulable = true);

public static class CleanCategories
{
    public const string UserTemp = "userTemp", WindowsTemp = "windowsTemp", Thumbnails = "thumbnails",
        CrashDumps = "crashDumps", Browsers = "browserCaches", Developer = "devCaches", RecycleBin = "recycleBin",
        WindowsUpdate = "windowsUpdate";

    public static IReadOnlyList<CleanCategory> All { get; } =
    [
        new(UserTemp, "Temporary files", "Your temp folder (%TEMP%). Only files older than the safety age.", true, UsesSafetyAge: true),
        new(WindowsTemp, "Windows temp", "C:\\Windows\\Temp — only what you can remove without administrator rights, older than the safety age.", true, UsesSafetyAge: true),
        new(Thumbnails, "Thumbnail cache", "Explorer's picture previews (thumbcache_*.db). Rebuilt automatically; files Explorer has open are skipped.", true, UsesSafetyAge: false),
        new(CrashDumps, "Crash dumps & error reports", "Crash dumps and Windows Error Reporting files in your local app data.", true, UsesSafetyAge: false),
        new(Browsers, "Browser caches", "Chrome, Edge, Brave, Opera, Vivaldi and Firefox cache folders only — never cookies, history or passwords.", true, UsesSafetyAge: false),
        new(Developer, "Developer caches", "npm, pip, NuGet HTTP, Yarn and Gradle download caches. They are re-downloaded when needed.", false, UsesSafetyAge: false),
        new(WindowsUpdate, "Windows Update & Delivery Optimization", "Downloaded update files. Needs Kitbar to run as administrator.", false, UsesSafetyAge: true),
        new(RecycleBin, "Recycle Bin", "Permanently empties the Recycle Bin on all drives.", false, UsesSafetyAge: false, Schedulable: false),
    ];

    public static CleanCategory? Find(string id) => All.FirstOrDefault(c => c.Id == id);
}

public static class CleanRules
{
    /// <summary>Cache folders inside a Chromium profile. Nothing else in a profile is ever touched.</summary>
    public static IReadOnlyList<string> ChromiumCacheFolders { get; } = ["Cache", "Code Cache", "GPUCache"];

    /// <summary>Firefox's disk cache folder inside a profile (under %LOCALAPPDATA%, never the roaming profile).</summary>
    public const string FirefoxCacheFolder = "cache2";

    public static readonly TimeSpan DefaultSafetyAge = TimeSpan.FromHours(24);

    /// <summary>"thumbcache_256.db", "thumbcache_idx.db"… (case-insensitive).</summary>
    public static bool IsThumbnailCache(string? fileName) =>
        fileName is not null
        && fileName.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase)
        && fileName.EndsWith(".db", StringComparison.OrdinalIgnoreCase)
        && fileName.Length > "thumbcache_.db".Length
        && fileName.IndexOfAny(['\\', '/']) < 0;

    /// <summary>True when the file was last written at least <paramref name="minAge"/> ago. Future timestamps are never old.</summary>
    public static bool IsOldEnough(DateTime lastWriteUtc, DateTime nowUtc, TimeSpan minAge)
    {
        if (minAge <= TimeSpan.Zero) return true;
        if (lastWriteUtc > nowUtc) return false;
        return nowUtc - lastWriteUtc >= minAge;
    }

    /// <summary>Clamps the user's safety age setting to something sane (at least 1 hour, at most 90 days).</summary>
    public static TimeSpan SafetyAge(double hours) =>
        double.IsFinite(hours) ? TimeSpan.FromHours(Math.Clamp(hours, 1, 24 * 90)) : DefaultSafetyAge;

    public static DateTime? NextRun(CleanSchedule schedule, DateTime? lastRunUtc, DateTime nowUtc) => schedule switch
    {
        CleanSchedule.Weekly => lastRunUtc is { } w ? w.AddDays(7) : nowUtc,
        CleanSchedule.Monthly => lastRunUtc is { } m ? m.AddMonths(1) : nowUtc,
        _ => null,
    };

    public static bool IsDue(CleanSchedule schedule, DateTime? lastRunUtc, DateTime nowUtc) =>
        NextRun(schedule, lastRunUtc, nowUtc) is { } next && nowUtc >= next;

    /// <summary>The categories a scheduled run may clean: chosen by the user, known, and schedulable.</summary>
    public static IReadOnlyList<string> ScheduledCategories(IEnumerable<string>? chosen) =>
        (chosen ?? []).Distinct().Where(id => CleanCategories.Find(id) is { Schedulable: true }).ToList();
}
