// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Kitbar.App.Services;
using Kitbar.Core.Cleanup;
using Kitbar.Core.Monitor;
using Microsoft.Win32;

namespace Kitbar.App.Features.Apps;

public enum LeftoverKind { InstallFolder, Folder, Shortcut, RegistryKey }

/// <summary>Something an uninstalled app left behind, shown as one checklist row.</summary>
public sealed class Leftover : INotifyPropertyChanged
{
    public required LeftoverKind Kind { get; init; }
    /// <summary>Full file path, or "HKCU\Software\…" for registry keys.</summary>
    public required string Path { get; init; }
    public required string Reason { get; init; }
    internal DeletionGuard? Guard { get; init; }
    internal string? RegistrySubKey { get; init; } // "Software\Vendor\App" under HKCU

    public string KindText => Kind switch
    {
        LeftoverKind.InstallFolder => "Install folder",
        LeftoverKind.Folder => "Folder",
        LeftoverKind.Shortcut => "Shortcut",
        _ => "Registry key",
    };

    private bool _checked;
    public bool IsChecked { get => _checked; set { _checked = value; Changed(); } }

    private long? _size;
    public long? Size { get => _size; set { _size = value; Changed(); Changed(nameof(SizeText)); } }
    public string SizeText => Kind == LeftoverKind.RegistryKey ? "—" : _size is { } s ? Units.Bytes(s) : "…";

    private string _status = "";
    public string Status { get => _status; set { _status = value; Changed(); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Finds leftovers. Read-only: everything it returns is a suggestion the user reviews.</summary>
internal static class LeftoverScanner
{
    private static string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f, Environment.SpecialFolderOption.DoNotVerify);

    private static string Roaming => F(Environment.SpecialFolder.ApplicationData);
    private static string Local => F(Environment.SpecialFolder.LocalApplicationData);
    private static string LocalLow => CleanupFs.KnownFolder(CleanupFs.LocalLow) ?? System.IO.Path.Combine(F(Environment.SpecialFolder.UserProfile), @"AppData\LocalLow");
    private static string ProgramData => F(Environment.SpecialFolder.CommonApplicationData);

    /// <summary>Registry vendors we never touch under HKCU\Software.</summary>
    private static readonly HashSet<string> RegistryNever = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Classes", "Policies", "Wow6432Node", "Clients", "RegisteredApplications", "AppDataLow", "Windows",
        "ODBC", "Intel", "NVIDIA Corporation", "Realtek", "AMD", "ATI", "Khronos", "Mozilla", "Google", "Apple Inc.",
        "Apple Computer, Inc.", "Adobe", "Oracle", "JavaSoft", "Valve", "Kitbar",
    };

    /// <summary>Folders that hold many apps' data: they can be searched, never removed.</summary>
    public static List<string> Structural()
    {
        var profile = F(Environment.SpecialFolder.UserProfile);
        var pf = F(Environment.SpecialFolder.ProgramFiles);
        var pf86 = F(Environment.SpecialFolder.ProgramFilesX86);
        var list = new List<string?>
        {
            System.IO.Path.GetDirectoryName(profile), profile, System.IO.Path.Combine(profile, "AppData"),
            Roaming, Local, LocalLow, ProgramData, pf, pf86,
            F(Environment.SpecialFolder.CommonProgramFiles), F(Environment.SpecialFolder.CommonProgramFilesX86),
            System.IO.Path.Combine(Local, "Programs"), System.IO.Path.Combine(Local, "Packages"), System.IO.Path.Combine(Local, "Temp"),
            System.IO.Path.Combine(Local, "Microsoft"), System.IO.Path.Combine(Roaming, "Microsoft"), System.IO.Path.Combine(ProgramData, "Microsoft"),
            System.IO.Path.Combine(ProgramData, "Package Cache"), System.IO.Path.Combine(pf, "WindowsApps"),
            F(Environment.SpecialFolder.StartMenu), F(Environment.SpecialFolder.CommonStartMenu),
            F(Environment.SpecialFolder.Programs), F(Environment.SpecialFolder.CommonPrograms),
            F(Environment.SpecialFolder.Startup), F(Environment.SpecialFolder.CommonStartup),
            System.IO.Path.GetTempPath(),
        };
        return list.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.TrimEnd('\\')).ToList();
    }

    private static IEnumerable<string> NeverInside(string? dataDir, IEnumerable<string> otherInstallDirs) =>
        CleanupFs.PersonalFolders(dataDir).Append(F(Environment.SpecialFolder.Windows)).Concat(otherInstallDirs);

    public static List<Leftover> Scan(InstalledApp app, bool stillInstalled, IReadOnlyList<RawEntry> allEntries, string? dataDir, CancellationToken ct)
    {
        var result = new List<Leftover>();
        var installDir = PathRules.Normalize(CleanupFs.Expand(app.InstallLocation ?? ""));
        var installName = installDir is null ? null : System.IO.Path.GetFileName(installDir);
        var identity = new AppIdentity(app.Name, app.Publisher, installName);
        var nameOnly = identity with { InstallFolderName = null };

        // Every other uninstall entry and package — hidden ones and duplicates included — protects its folders
        // (a leftover may neither be inside one nor contain one) and its name (#5: other versions/editions).
        var structural = Structural();
        var others = allEntries.Where(e => !e.IsEntryOf(app)).ToList();
        var otherIds = others
            .Select(e => new AppIdentity(e.Name ?? "", e.Publisher, NameOf(e.Folders.FirstOrDefault())))
            .Where(i => i.Name.Length > 0 || i.InstallFolderName is not null)
            .ToList();
        var protectedDirs = allEntries
            .Where(e => stillInstalled || !e.IsEntryOf(app))
            .SelectMany(e => e.Folders)
            .Select(f => PathRules.Normalize(CleanupFs.Expand(f ?? "")))
            .OfType<string>()
            .Where(p => PathRules.Depth(p) >= 1 && !IsSystemPath(p, structural))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var never = NeverInside(dataDir, protectedDirs).ToList();
        var guard = new DeletionGuard([Roaming, Local, LocalLow, ProgramData, F(Environment.SpecialFolder.ProgramFiles), F(Environment.SpecialFolder.ProgramFilesX86)],
            never, structural, minDepth: 2, expand: CleanupFs.Expand);

        void Add(LeftoverKind kind, string path, string reason, DeletionGuard g, bool check = false)
        {
            var n = g.Prepare(path);
            if (n is null) return;
            if (g.Check(n) is { } why) { Log.Info($"Leftover {n} not offered: {why}"); return; }
            if (result.Any(r => r.Kind != LeftoverKind.RegistryKey && (PathRules.IsSameOrInside(n, r.Path)))) return;
            result.RemoveAll(r => r.Kind != LeftoverKind.RegistryKey && PathRules.IsStrictlyInside(r.Path, n) && !r.IsChecked);
            result.Add(new Leftover { Kind = kind, Path = n, Reason = reason, Guard = g, IsChecked = check });
        }

        bool Mine(string name, bool underVendor = false) =>
            LeftoverMatcher.IsStrongMatch(name, identity, underVendor) && !LeftoverMatcher.BelongsToAnother(name, otherIds, underVendor);

        // 1. The install folder, if the uninstaller left it behind.
        if (!app.IsStoreApp && installDir is not null && Directory.Exists(installDir) && !CleanupFs.IsReparsePoint(new DirectoryInfo(installDir))
            && !LeftoverMatcher.IsInfrastructure(installName) && !LeftoverMatcher.IsSharedVendor(installName))
        {
            string[] standardRoots = [F(Environment.SpecialFolder.ProgramFiles), F(Environment.SpecialFolder.ProgramFilesX86), System.IO.Path.Combine(Local, "Programs")];
            bool inStandard = standardRoots.Any(r => PathRules.IsStrictlyInside(installDir, CleanupFs.Expand(r))) && guard.Check(installDir) is null;
            bool nameMatches = LeftoverMatcher.IsStrongMatch(installName, nameOnly) && !LeftoverMatcher.BelongsToAnother(installName, otherIds);
            bool uninstallerInside = PathRules.IsStrictlyInside(CleanupFs.Expand(app.UninstallerPath ?? ""), installDir)
                || PathRules.IsStrictlyInside(CleanupFs.Expand(UninstallCommand.ParseIconLocation(app.DisplayIcon)?.Path ?? ""), installDir);
            var (modified, unrelated, project) = InspectInstallFolder(installDir, app.InstallDate, ct);
            var offer = InstallFolderRules.Decide(new InstallFolderFacts(inStandard, nameMatches, uninstallerInside, stillInstalled,
                app.IsStoreApp, modified, unrelated, project));
            if (offer != InstallFolderOffer.No)
            {
                var g = guard.Check(installDir) is null ? guard
                    : new DeletionGuard([System.IO.Path.GetPathRoot(installDir)], never, structural, minDepth: 1, expand: CleanupFs.Expand);
                var notes = new List<string>();
                if (!inStandard) notes.Add("outside the usual install folders");
                if (!nameMatches) notes.Add("its name doesn't match the app");
                if (!uninstallerInside) notes.Add("the uninstaller wasn't in it");
                if (modified) notes.Add("has files changed after install");
                var reason = offer == InstallFolderOffer.Ticked ? "The app's install folder" : "Install folder — check it first: " + string.Join(", ", notes);
                Add(LeftoverKind.InstallFolder, installDir, reason, g, check: offer == InstallFolderOffer.Ticked);
            }
            else Log.Info($"Install folder {installDir} not offered (standard={inStandard}, name={nameMatches}, uninstaller={uninstallerInside}, modified={modified}, unrelated={unrelated}, project={project})");
        }

        // 2. App data and program folders whose names match (and match no other installed app).
        string[] roots = [Roaming, Local, LocalLow, System.IO.Path.Combine(Local, "Programs"), ProgramData,
            F(Environment.SpecialFolder.ProgramFiles), F(Environment.SpecialFolder.ProgramFilesX86)];
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var d in CleanupFs.SubDirs(root))
            {
                if (LeftoverMatcher.IsStrongMatch(d.Name, identity))
                {
                    if (!LeftoverMatcher.BelongsToAnother(d.Name, otherIds))
                        Add(LeftoverKind.Folder, d.FullName, $"Named like the app ({d.Name})", guard);
                    continue;
                }
                if (!LeftoverMatcher.IsVendorFolder(d.Name, identity)) continue;
                var children = CleanupFs.SubDirs(d.FullName);
                var loose = LooseFiles(d.FullName);
                if (loose is not null && !LeftoverMatcher.BelongsToAnother(d.Name, otherIds)
                    && children.All(c => !LeftoverMatcher.BelongsToAnother(c.Name, otherIds, underVendorFolder: true))
                    && LeftoverMatcher.CanOfferWholeVendorFolder(d.Name, identity, children.Select(c => c.Name), loose))
                {
                    Add(LeftoverKind.Folder, d.FullName, $"Publisher folder that only holds this app ({d.Name})", guard);
                    continue;
                }
                foreach (var c in children)
                    if (Mine(c.Name, underVendor: true))
                        Add(LeftoverKind.Folder, c.FullName, $"Named like the app, in the {d.Name} folder", guard);
            }
        }

        // Store apps: their per-user data folder, if Windows didn't remove it.
        if (app.IsStoreApp && !stillInstalled && !string.IsNullOrEmpty(app.PackageFamilyName))
        {
            var pkg = System.IO.Path.Combine(Local, "Packages", app.PackageFamilyName);
            if (Directory.Exists(pkg)) Add(LeftoverKind.Folder, pkg, "The Store app's data folder", guard);
        }

        // 3. Start-menu shortcuts that point at files that no longer exist.
        ct.ThrowIfCancellationRequested();
        ScanShortcuts(identity, installDir, guard, n => Mine(n), (k, p, r, g, c) => Add(k, p, r, g, c));

        // 4. HKCU\Software\<Publisher>\<App>.
        ct.ThrowIfCancellationRequested();
        ScanRegistry(identity, otherIds, result);

        return result;
    }

    private static string? NameOf(string? folder)
    {
        var n = PathRules.Normalize(folder);
        return n is null || PathRules.Depth(n) < 1 ? null : System.IO.Path.GetFileName(n);
    }

    /// <summary>Files directly in a folder (null when unreadable).</summary>
    private static List<string>? LooseFiles(string dir)
    {
        try { return new DirectoryInfo(dir).EnumerateFiles().Select(f => f.Name).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Changed after the install day? How many top-level items look like a person's files? A code project?</summary>
    private static (bool Modified, int Unrelated, bool Project) InspectInstallFolder(string dir, DateTime? installDate, CancellationToken ct)
    {
        int unrelated = 0; bool project = false, modified = false;
        try
        {
            foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                bool isDir = e is DirectoryInfo;
                if (InstallFolderRules.IsProjectMarker(e.Name)) project = true;
                if (InstallFolderRules.IsUserContent(e.Name, isDir)) unrelated++;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (true, int.MaxValue, true); } // unreadable: don't offer
        if (installDate is not null)
        {
            int n = 0;
            foreach (var f in CleanupFs.Files(dir, ct))
            {
                try { if (InstallFolderRules.ChangedAfterInstall(f.LastWriteTime, installDate)) { modified = true; break; } }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                if (++n > 50_000) { modified = true; break; } // too big to vouch for
            }
        }
        return (modified, unrelated, project);
    }

    private static bool IsSystemPath(string p, IReadOnlyList<string> structural) =>
        PathRules.IsSameOrInside(p, F(Environment.SpecialFolder.Windows)) || structural.Any(s => PathRules.SamePath(s, p));

    private static void ScanShortcuts(AppIdentity identity, string? installDir, DeletionGuard guard, Func<string, bool> mine,
        Action<LeftoverKind, string, string, DeletionGuard, bool> add)
    {
        var windows = F(Environment.SpecialFolder.Windows);
        foreach (var programs in new[] { F(Environment.SpecialFolder.Programs), F(Environment.SpecialFolder.CommonPrograms) })
        {
            if (!Directory.Exists(programs)) continue;
            var broken = new List<string>();
            foreach (var lnk in ShortcutFiles(programs, 3))
            {
                var target = ShortcutTarget(lnk);
                var t = PathRules.Normalize(target);
                if (t is null || PathRules.IsSameOrInside(t, windows)) continue;           // advertised / system shortcuts
                var drive = System.IO.Path.GetPathRoot(t);
                if (drive is null || !Directory.Exists(drive)) continue;                    // drive not connected: can't tell
                if (File.Exists(t) || Directory.Exists(t)) continue;
                var parent = System.IO.Path.GetDirectoryName(lnk)!;
                bool related = (installDir is not null && PathRules.IsSameOrInside(CleanupFs.Expand(t), installDir))
                    || mine(System.IO.Path.GetFileNameWithoutExtension(lnk))
                    || (!PathRules.SamePath(parent, programs) && mine(System.IO.Path.GetFileName(parent)));
                if (related) broken.Add(lnk);
            }

            // A matching Start-menu folder holding nothing but these dead shortcuts goes as a whole.
            foreach (var group in broken.GroupBy(l => System.IO.Path.GetDirectoryName(l)!, StringComparer.OrdinalIgnoreCase))
            {
                var dir = group.Key;
                bool folderIsApps = !PathRules.SamePath(dir, programs)
                    && PathRules.SamePath(System.IO.Path.GetDirectoryName(dir), programs)
                    && mine(System.IO.Path.GetFileName(dir))
                    && OnlyContains(dir, group);
                if (folderIsApps) add(LeftoverKind.Shortcut, dir, "Start-menu folder with only dead shortcuts", guard, false);
                else foreach (var l in group) add(LeftoverKind.Shortcut, l, "Start-menu shortcut to a file that no longer exists", guard, false);
            }
        }
    }

    private static bool OnlyContains(string dir, IEnumerable<string> allowed)
    {
        var set = new HashSet<string>(allowed, StringComparer.OrdinalIgnoreCase);
        try
        {
            var d = new DirectoryInfo(dir);
            if (d.EnumerateDirectories().Any()) return false;
            return d.EnumerateFiles().All(f => set.Contains(f.FullName) || f.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static IEnumerable<string> ShortcutFiles(string root, int maxDepth)
    {
        var list = new List<string>();
        void Walk(string dir, int depth)
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*.lnk")) list.Add(f);
                if (depth < maxDepth)
                    foreach (var d in CleanupFs.SubDirs(dir)) Walk(d.FullName, depth + 1);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Walk(root, 1);
        return list;
    }

    // ---- registry

    private static void ScanRegistry(AppIdentity identity, IReadOnlyList<AppIdentity> otherIds, List<Leftover> result)
    {
        try
        {
            using var software = Registry.CurrentUser.OpenSubKey("Software");
            if (software is null) return;
            foreach (var name in software.GetSubKeyNames())
            {
                if (RegistryNever.Contains(name)) continue;
                if (LeftoverMatcher.IsStrongMatch(name, identity))
                {
                    if (!LeftoverMatcher.BelongsToAnother(name, otherIds))
                        AddKey(result, $@"Software\{name}", $"Named like the app ({name})");
                    continue;
                }
                if (!LeftoverMatcher.IsVendorFolder(name, identity)) continue;
                using var vendor = software.OpenSubKey(name);
                if (vendor is null) continue;
                var subs = vendor.GetSubKeyNames();
                if (!LeftoverMatcher.BelongsToAnother(name, otherIds)
                    && subs.All(x => !LeftoverMatcher.BelongsToAnother(x, otherIds, underVendorFolder: true))
                    && LeftoverMatcher.CanOfferWholeVendorFolder(name, identity, subs, vendor.GetValueNames()))
                {
                    AddKey(result, $@"Software\{name}", "Publisher key that only holds this app");
                    continue;
                }
                foreach (var x in subs)
                    if (LeftoverMatcher.IsStrongMatch(x, identity, underVendorFolder: true) && !LeftoverMatcher.BelongsToAnother(x, otherIds, underVendorFolder: true))
                        AddKey(result, $@"Software\{name}\{x}", $"Named like the app, under {name}");
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Log.Error("Registry leftover scan failed", ex);
        }
    }

    private static void AddKey(List<Leftover> result, string subKey, string reason)
    {
        if (!IsSafeRegistryKey(subKey)) return;
        result.Add(new Leftover { Kind = LeftoverKind.RegistryKey, Path = @"HKEY_CURRENT_USER\" + subKey, RegistrySubKey = subKey, Reason = reason });
    }

    /// <summary>Only "Software\X" or "Software\X\Y" under HKCU, never a protected vendor.</summary>
    public static bool IsSafeRegistryKey(string? subKey)
    {
        if (string.IsNullOrWhiteSpace(subKey)) return false;
        var parts = subKey.Split('\\');
        if (parts.Length is < 2 or > 3 || !parts[0].Equals("Software", StringComparison.OrdinalIgnoreCase)) return false;
        if (parts.Any(p => p.Length == 0 || p.Trim() != p)) return false;
        return !RegistryNever.Contains(parts[1]);
    }

    // ---- shortcuts (IShellLink)

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class CShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr findData, uint flags);
    }

    /// <summary>The path a .lnk points at, without resolving or touching the target. Null when unreadable.</summary>
    public static string? ShortcutTarget(string lnk)
    {
        object? link = null;
        try
        {
            link = new CShellLink();
            ((IPersistFile)link).Load(lnk, 0);
            var sb = new StringBuilder(1024);
            ((IShellLinkW)link).GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            var s = sb.ToString();
            return s.Length == 0 ? null : Environment.ExpandEnvironmentVariables(s);
        }
        catch (Exception) { return null; }
        finally { if (link is not null) Marshal.ReleaseComObject(link); }
    }
}

/// <summary>Removes the leftovers the user ticked: files and folders to the Recycle Bin, registry keys after a .reg backup.</summary>
internal static class LeftoverRemover
{
    public sealed record Outcome(int Removed, int Skipped, int Failed, string? BackupFolder);

    public static Outcome Remove(IReadOnlyList<Leftover> items, string backupDir, Action<string> status, CancellationToken ct)
    {
        int removed = 0, skipped = 0, failed = 0;
        string? backups = null;
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            status($"Removing {item.Path}…");
            if (item.Kind == LeftoverKind.RegistryKey)
            {
                var r = RemoveKey(item, backupDir, out var err);
                item.Status = r ? "Removed (backup saved)" : "Not removed: " + err;
                if (r) { removed++; backups = backupDir; } else failed++;
                continue;
            }
            if (item.Guard is null) { item.Status = "Not removed: no safety check"; failed++; continue; }
            switch (CleanupFs.Recycle(item.Path, item.Guard, out var error))
            {
                case CleanupFs.Outcome.Done: removed++; item.Status = "Moved to the Recycle Bin"; break;
                case CleanupFs.Outcome.Skipped: skipped++; item.Status = "Not removed: " + error; break;
                default: failed++; item.Status = "Not removed: " + error; break;
            }
        }
        Log.Info($"Uninstaller leftovers: {removed} removed, {skipped} skipped, {failed} failed");
        return new Outcome(removed, skipped, failed, backups);
    }

    private static bool RemoveKey(Leftover item, string backupDir, out string? error)
    {
        error = null;
        var sub = item.RegistrySubKey;
        if (!LeftoverScanner.IsSafeRegistryKey(sub)) { error = "not a key Kitbar may remove"; return false; }
        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(sub!))
                if (k is null) return true; // already gone

            Directory.CreateDirectory(backupDir);
            var safe = string.Concat(sub!.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Replace('\\', '_');
            var file = System.IO.Path.Combine(backupDir, $"{DateTime.Now:yyyyMMdd-HHmmss} HKCU_{safe}.reg");
            var psi = new ProcessStartInfo("reg.exe")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
            };
            psi.ArgumentList.Add("export");
            psi.ArgumentList.Add(@"HKCU\" + sub);
            psi.ArgumentList.Add(file);
            psi.ArgumentList.Add("/y");
            using (var p = Process.Start(psi)!)
            {
                var stdout = p.StandardOutput.ReadToEndAsync();
                var stderr = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(30_000))
                {
                    try { p.Kill(entireProcessTree: true); } catch (Exception) { }
                    error = "backup timed out, so the key was kept";
                    return false;
                }
                p.WaitForExit(); // let the output readers finish
                if (p.ExitCode != 0) { error = "backup failed, so the key was kept: " + (stderr.IsCompleted ? stderr.Result.Trim() : ""); return false; }
                _ = stdout;
            }
            if (!File.Exists(file) || new FileInfo(file).Length == 0) { error = "backup file is missing"; return false; }

            Registry.CurrentUser.DeleteSubKeyTree(sub!, throwOnMissingSubKey: false);
            Log.Info($"Removed HKCU\\{sub} (backup {file})");
            return true;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            error = ex.Message;
            Log.Error($"Removing HKCU\\{sub} failed", ex);
            return false;
        }
    }
}
