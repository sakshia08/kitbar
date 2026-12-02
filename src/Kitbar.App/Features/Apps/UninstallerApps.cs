// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kitbar.App.Services;
using Kitbar.Core.Cleanup;
using Kitbar.Core.Monitor;
using Microsoft.Win32;

namespace Kitbar.App.Features.Apps;

/// <summary>One installed app: a classic Uninstall registry entry or a Store/MSIX package.</summary>
public sealed class InstalledApp : INotifyPropertyChanged
{
    public required string Name { get; init; }
    public string Publisher { get; init; } = "";
    public string Version { get; init; } = "";
    public DateTime? InstallDate { get; init; }
    public string InstallDateText => InstallDate?.ToString("d MMM yyyy") ?? "";
    public bool IsStoreApp { get; init; }
    public string SourceText => IsStoreApp ? "Store app" : Hive == RegistryHive.CurrentUser ? "Just you" : "All users";

    private long? _size;
    /// <summary>Bytes: EstimatedSize, or the install folder measured later.</summary>
    public long? Size { get => _size; set { _size = value; Changed(); Changed(nameof(SizeText)); } }
    public string SizeText => _size is > 0 ? Units.Bytes(_size.Value) : "";

    private ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set { _icon = value; Changed(); } }

    // where it came from
    internal RegistryHive Hive { get; init; }
    internal RegistryView View { get; init; }
    internal string KeyName { get; init; } = "";
    internal string? UninstallString { get; init; }
    internal string? QuietUninstallString { get; init; }
    internal string? MsiProductCode { get; init; }
    internal string? InstallLocation { get; init; }
    internal string? DisplayIcon { get; init; }
    internal bool NoRemove { get; init; }
    internal string? PackageFullName { get; init; }
    internal string? PackageFamilyName { get; init; }
    internal string? LogoPath { get; init; }
    internal bool SizeIsEstimate { get; init; }

    public bool CanQuiet => !IsStoreApp && (MsiProductCode is not null || !string.IsNullOrWhiteSpace(QuietUninstallString));

    /// <summary>The program the uninstaller runs from, when it's a full path (used as evidence for the install folder).</summary>
    internal string? UninstallerPath
    {
        get
        {
            var (file, _) = UninstallCommand.Split(UninstallString);
            return PathRules.Normalize(file) is not null ? file : null;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One uninstall entry or package as stored, for protecting its folders. <paramref name="PackageFullName"/> is set for packages.</summary>
internal sealed record RawEntry(RegistryHive Hive, RegistryView View, string KeyName, string? Name, string? Publisher,
    IReadOnlyList<string?> Folders, string? PackageFullName)
{
    public bool IsEntryOf(InstalledApp app) => app.IsStoreApp
        ? PackageFullName is not null && PackageFullName == app.PackageFullName
        : PackageFullName is null && KeyName.Equals(app.KeyName, StringComparison.OrdinalIgnoreCase) && Hive == app.Hive && View == app.View;
}

/// <summary>Reads installed apps from the registry and the Store package list. Read-only.</summary>
internal static class AppCatalog
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public static List<InstalledApp> Read(CancellationToken ct)
    {
        var list = new List<InstalledApp>();
        ReadHive(list, RegistryHive.LocalMachine, RegistryView.Registry64);
        ReadHive(list, RegistryHive.LocalMachine, RegistryView.Registry32);
        ReadHive(list, RegistryHive.CurrentUser, RegistryView.Registry64);
        ct.ThrowIfCancellationRequested();
        try { ReadStore(list); }
        catch (Exception ex) { Log.Error("Reading Store apps failed", ex); }
        return list
            .GroupBy(a => (a.Name.ToLowerInvariant(), a.Version, a.IsStoreApp))
            .Select(g => g.First())
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static void ReadHive(List<InstalledApp> list, RegistryHive hive, RegistryView view)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var root = baseKey.OpenSubKey(UninstallKey);
            if (root is null) return;
            foreach (var keyName in root.GetSubKeyNames())
            {
                try
                {
                    using var k = root.OpenSubKey(keyName);
                    if (k is null) continue;
                    var name = Str(k, "DisplayName");
                    if (UninstallCommand.IsHidden(name, (int)Int(k, "SystemComponent"), Str(k, "ParentKeyName"), Str(k, "ReleaseType"))) continue;
                    var uninstall = Str(k, "UninstallString");
                    var msi = UninstallCommand.MsiProductCode(uninstall, keyName, Int(k, "WindowsInstaller") == 1);
                    if (string.IsNullOrWhiteSpace(uninstall) && msi is null) continue; // nothing we could run
                    long kb = Int(k, "EstimatedSize");
                    list.Add(new InstalledApp
                    {
                        Name = name!.Trim(),
                        Publisher = Str(k, "Publisher")?.Trim() ?? "",
                        Version = Str(k, "DisplayVersion")?.Trim() ?? "",
                        InstallDate = UninstallCommand.ParseInstallDate(Str(k, "InstallDate")),
                        Size = kb > 0 ? kb * 1024 : null,
                        SizeIsEstimate = kb > 0,
                        Hive = hive, View = view, KeyName = keyName,
                        UninstallString = uninstall,
                        QuietUninstallString = Str(k, "QuietUninstallString"),
                        MsiProductCode = msi,
                        InstallLocation = Clean(Str(k, "InstallLocation")),
                        DisplayIcon = Str(k, "DisplayIcon"),
                        NoRemove = Int(k, "NoRemove") == 1,
                    });
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Log.Error($"Reading {hive} uninstall entries failed", ex);
        }
    }

    private static string? Clean(string? path)
    {
        var p = path?.Trim().Trim('"').Trim();
        return string.IsNullOrEmpty(p) ? null : Environment.ExpandEnvironmentVariables(p).TrimEnd('\\');
    }

    private static string? Str(RegistryKey k, string name) => k.GetValue(name) switch
    {
        string s => s,
        string[] a => string.Join(" ", a),
        null => null,
        var o => o.ToString(),
    };

    private static long Int(RegistryKey k, string name) => k.GetValue(name) switch
    {
        int i => (uint)i,
        long l => l,
        string s when long.TryParse(s, out var v) => v,
        _ => 0,
    };

    /// <summary>
    /// Every uninstall entry and every package, unfiltered and not de-duplicated — hidden components, updates and
    /// frameworks included. Used only to protect other software's folders and names from the leftover scan.
    /// </summary>
    public static List<RawEntry> ReadAllRaw()
    {
        var list = new List<RawEntry>();
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Registry64), (RegistryHive.CurrentUser, RegistryView.Registry32) })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var root = baseKey.OpenSubKey(UninstallKey);
                if (root is null) continue;
                foreach (var keyName in root.GetSubKeyNames())
                {
                    try
                    {
                        using var k = root.OpenSubKey(keyName);
                        if (k is null) continue;
                        var (uninstaller, _) = UninstallCommand.Split(Str(k, "UninstallString"));
                        var icon = UninstallCommand.ParseIconLocation(Str(k, "DisplayIcon"))?.Path;
                        list.Add(new RawEntry(hive, view, keyName, Str(k, "DisplayName")?.Trim(), Str(k, "Publisher")?.Trim(),
                            [Clean(Str(k, "InstallLocation")), DirOf(icon), DirOf(Environment.ExpandEnvironmentVariables(uninstaller))], null));
                    }
                    catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var pm = new global::Windows.Management.Deployment.PackageManager();
            foreach (var p in pm.FindPackagesForUser(""))
            {
                try
                {
                    string? name = null, path = null;
                    try { name = p.DisplayName; } catch (Exception) { }
                    try { path = p.InstalledPath; } catch (Exception) { }
                    if (name?.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) == true) name = null;
                    list.Add(new RawEntry(default, default, "", name, null,
                        [path, Path.Combine(local, "Packages", p.Id.FamilyName)], p.Id.FullName));
                }
                catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException) { }
            }
        }
        catch (Exception ex) { Log.Error("Reading packages for protection failed", ex); }
        return list;
    }

    private static string? DirOf(string? file)
    {
        if (string.IsNullOrWhiteSpace(file) || PathRules.Normalize(file) is null) return null;
        try { return Path.GetDirectoryName(file); } catch (ArgumentException) { return null; }
    }

    /// <summary>Whether the app's entry still exists (re-read after its uninstaller ran).</summary>
    public static bool StillInstalled(InstalledApp app)
    {
        try
        {
            if (app.IsStoreApp)
            {
                var pm = new global::Windows.Management.Deployment.PackageManager();
                return pm.FindPackagesForUser("").Any(p => p.Id.FullName == app.PackageFullName);
            }
            using var baseKey = RegistryKey.OpenBaseKey(app.Hive, app.View);
            using var k = baseKey.OpenSubKey(UninstallKey + "\\" + app.KeyName);
            return k is not null;
        }
        catch (Exception ex)
        {
            Log.Error("Checking whether an app is still installed failed", ex);
            return true; // unknown: assume it's still there, so nothing gets pre-checked
        }
    }

    // ---- Store

    private static void ReadStore(List<InstalledApp> list)
    {
        var pm = new global::Windows.Management.Deployment.PackageManager();
        foreach (var p in pm.FindPackagesForUser(""))
        {
            try
            {
                if (p.IsFramework || p.IsResourcePackage) continue;
                if (p.SignatureKind == global::Windows.ApplicationModel.PackageSignatureKind.System) continue;
                var name = p.DisplayName;
                if (string.IsNullOrWhiteSpace(name) || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) continue;
                var v = p.Id.Version;
                string? location = null, logo = null;
                try { location = p.InstalledPath; } catch (Exception) { }
                try { logo = p.Logo?.LocalPath; } catch (Exception) { }
                list.Add(new InstalledApp
                {
                    Name = name.Trim(),
                    Publisher = p.PublisherDisplayName ?? "",
                    Version = $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}",
                    InstallDate = p.InstalledDate.Year > 1990 ? p.InstalledDate.LocalDateTime : null,
                    IsStoreApp = true,
                    PackageFullName = p.Id.FullName,
                    PackageFamilyName = p.Id.FamilyName,
                    InstallLocation = location,
                    LogoPath = logo,
                });
            }
            catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException) { }
        }
    }

    // ---- Icons and sizes (background, one app at a time)

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[]? small, uint count);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    /// <summary>A frozen 32 px icon, or null.</summary>
    public static ImageSource? LoadIcon(InstalledApp app)
    {
        try
        {
            if (app.IsStoreApp) return LoadLogo(app.LogoPath);
            var loc = UninstallCommand.ParseIconLocation(app.DisplayIcon);
            string? file = loc?.Path;
            int index = loc?.Index ?? 0;
            if (file is null || !File.Exists(file)) { file = app.UninstallerPath; index = 0; }
            if (file is null || !File.Exists(file)) return null;
            var large = new IntPtr[1];
            if (ExtractIconEx(file, index, large, null, 1) == 0 || large[0] == IntPtr.Zero)
            {
                if (index == 0 || ExtractIconEx(file, 0, large, null, 1) == 0 || large[0] == IntPtr.Zero) return null;
            }
            try
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(large[0], Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
                src.Freeze();
                return src;
            }
            finally { DestroyIcon(large[0]); }
        }
        catch (Exception) { return null; }
    }

    private static ImageSource? LoadLogo(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var file = path;
        if (!File.Exists(file))
        {
            // Store logos are usually stored with a scale qualifier: StoreLogo.scale-100.png
            var dir = Path.GetDirectoryName(path);
            if (dir is null || !Directory.Exists(dir)) return null;
            var stem = Path.GetFileNameWithoutExtension(path);
            file = Directory.EnumerateFiles(dir, stem + ".*" + Path.GetExtension(path))
                .OrderBy(f => f.Contains("scale-100", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .FirstOrDefault();
            if (file is null) return null;
        }
        var img = new BitmapImage();
        img.BeginInit();
        img.UriSource = new Uri(file);
        img.DecodePixelWidth = 32;
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.EndInit();
        img.Freeze();
        return img;
    }

    /// <summary>Measures the install folder of an app with no EstimatedSize. Never follows links.</summary>
    public static long? MeasureSize(InstalledApp app, CancellationToken ct)
    {
        var loc = app.InstallLocation;
        if (string.IsNullOrEmpty(loc) || PathRules.Depth(loc) < 1 || !Directory.Exists(loc)) return null;
        if (LeftoverScanner.Structural().Any(s => PathRules.IsSameOrInside(s, loc))) return null; // bogus entry like "C:\Program Files"
        var (bytes, _) = CleanupFs.Size(loc, ct);
        return bytes > 0 ? bytes : null;
    }
}
