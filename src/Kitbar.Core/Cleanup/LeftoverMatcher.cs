// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;
using System.Text.RegularExpressions;

namespace Kitbar.Core.Cleanup;

/// <summary>What we know about an app whose leftovers we look for.</summary>
/// <param name="InstallFolderName">Last segment of InstallLocation, if any.</param>
public sealed record AppIdentity(string Name, string? Publisher = null, string? InstallFolderName = null);

/// <summary>
/// Decides whether a folder or registry key name belongs to an app. Deliberately strict: a leftover
/// we miss costs a few megabytes, a wrong match could cost someone's data.
/// </summary>
public static partial class LeftoverMatcher
{
    /// <summary>Words that say nothing about which app it is.</summary>
    private static readonly HashSet<string> Generic = new(StringComparer.Ordinal)
    {
        "inc", "incorporated", "llc", "ltd", "limited", "corp", "corporation", "co", "company", "gmbh", "ag", "sa", "srl",
        "bv", "pty", "plc", "kg", "oy", "ab", "sas", "spa", "software", "technologies", "technology", "systems", "solutions",
        "labs", "group", "international", "the", "setup", "installer", "install", "uninstall", "uninstaller", "version",
        "edition", "update", "x64", "x86", "amd64", "arm64", "win32", "win64", "bit", "and", "beta", "release", "stable",
        "remove", "only", "per", "user", "machine", "wide",
    };

    /// <summary>Vendors with many products: their folder is never a leftover by itself, only a matching subfolder can be.</summary>
    private static readonly HashSet<string> SharedVendors = new(StringComparer.Ordinal)
    {
        "microsoft", "windows", "google", "adobe", "apple", "mozilla", "intel", "nvidia", "amd", "realtek", "oracle", "java",
        "jetbrains", "autodesk", "logitech", "corsair", "razer", "valve", "epicgames", "electronicarts", "ea", "eagames",
        "ubisoft", "hp", "hewlettpackard", "dell", "lenovo", "asus", "acer", "samsung", "sony", "ibm", "cisco", "vmware",
        "citrix", "github", "python", "nodejs", "docker", "unity", "unitytechnologies", "blizzard", "blizzardentertainment",
        "riotgames", "rockstargames", "gog", "steam", "steamlibrary", "dotnet", "nuget", "npm",
    };

    /// <summary>Folder names that are infrastructure, never an app's own folder.</summary>
    private static readonly HashSet<string> NeverMatch = new(StringComparer.Ordinal)
    {
        "temp", "tmp", "cache", "caches", "logs", "log", "data", "config", "settings", "programs", "commonfiles", "packages",
        "installer", "installers", "packagecache", "windowsapps", "windows", "microsoft", "crashdumps", "crashreports",
        "applicationdata", "history", "desktop", "documents", "downloads", "music", "pictures", "videos", "startmenu",
        "programfiles", "programdata", "appdata", "local", "locallow", "roaming", "users", "public", "default", "system",
        "system32", "drivers", "fonts", "updates", "update", "backup", "backups", "plugins", "tools", "bin", "lib", "app",
        "apps", "application", "applications", "games", "steamapps", "common", "shared", "sharedfiles", "comms",
        "connecteddevicesplatform", "d3dscache", "publishers", "squirreltemp", "virtualstore", "onedrive",
    };

    /// <summary>Everyday product words: "Editor" alone is never specific enough to be "Acme Editor"'s folder.</summary>
    private static readonly HashSet<string> CommonProductWords = new(StringComparer.Ordinal)
    {
        "editor", "player", "viewer", "browser", "studio", "launcher", "client", "manager", "tools", "tool", "office",
        "reader", "writer", "driver", "drivers", "assistant", "helper", "service", "services", "agent", "center", "centre",
        "hub", "suite", "runtime", "sdk", "framework", "toolkit", "utility", "utilities", "monitor", "connect", "sync",
        "cloud", "drive", "link", "mail", "chat", "notes", "photos", "camera", "music", "video", "media", "games", "game",
        "store", "updater", "desktop", "server", "console", "terminal", "shell", "explorer", "workspace", "workplace",
        "support", "maps", "translator", "keyboard", "mouse", "audio", "sound", "display", "print", "printer", "scanner",
        "backup", "security", "antivirus", "vpn", "firewall", "app", "apps", "core", "common", "shared", "plugin",
        "plugins", "extension", "extensions", "codec", "codecs", "components", "redistributable", "library", "engine",
        "program", "main", "current", "home", "latest", "default", "local", "portable", "x", "bin64", "bin32", "release",
        "start", "run", "test", "demo", "trial", "free", "pro", "lite", "plus", "new", "old", "my", "project", "projects",
        "work", "files", "folder", "temp", "user", "users", "content", "resources", "assets", "share", "setup",
    };

    [GeneratedRegex(@"[\(\[][^\)\]]*[\)\]]")]
    private static partial Regex Bracketed();

    [GeneratedRegex(@"^v?\d+(\.\d+)+[a-z]?$|^v\d+$")]
    private static partial Regex DottedVersion();

    [GeneratedRegex(@"^\d+$")]
    private static partial Regex Number();

    /// <summary>Significant lowercase words of a name: no versions, architectures, legal suffixes or filler.</summary>
    public static IReadOnlyList<string> Tokens(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return [];
        var s = name.ToLowerInvariant();
        var noBrackets = Bracketed().Replace(s, " ");
        if (noBrackets.Any(char.IsLetterOrDigit)) s = noBrackets;
        var raw = new List<string>();
        var sb = new StringBuilder();
        foreach (var ch in s)
        {
            if (char.IsLetterOrDigit(ch) || ch == '.') sb.Append(ch);
            else { Flush(); }
        }
        Flush();

        var result = new List<string>();
        for (int i = 0; i < raw.Count; i++)
        {
            var t = raw[i];
            if (DottedVersion().IsMatch(t)) continue;
            if (i > 0 && Number().IsMatch(t)) continue;               // "Office 2016", "Python 3" (but keep the 7 in "7-Zip")
            if (t == "windows" && i > 0 && raw[i - 1] == "for") continue; // "… for Windows"
            if (t == "for" && i + 1 < raw.Count && raw[i + 1] == "windows") continue;
            var plain = t.Replace(".", "");
            if (plain.Length == 0 || Generic.Contains(plain)) continue;
            result.Add(plain);
        }
        return result;

        void Flush()
        {
            if (sb.Length == 0) return;
            var t = sb.ToString().Trim('.');
            sb.Clear();
            if (t.Length > 0) raw.Add(t);
        }
    }

    /// <summary>The tokens glued together: "GitHub Desktop" and "GitHubDesktop" both become "githubdesktop".</summary>
    public static string Key(string? name) => string.Concat(Tokens(name));

    private static string TrimDigits(string key) => key.TrimEnd("0123456789".ToCharArray());

    public static bool IsSharedVendor(string? folderName)
    {
        var k = Key(folderName);
        var raw = Squash(folderName);
        return SharedVendors.Contains(k) || SharedVendors.Contains(raw);
    }

    /// <summary>Infrastructure names (Temp, Cache, Programs, Microsoft…) that never belong to one app.</summary>
    public static bool IsInfrastructure(string? folderName)
    {
        var raw = Squash(folderName);
        return raw.Length == 0 || NeverMatch.Contains(raw) || NeverMatch.Contains(Key(folderName));
    }

    /// <summary>Lowercase letters and digits only, nothing removed ("Common Files" → "commonfiles").</summary>
    private static string Squash(string? s) =>
        s is null ? "" : string.Concat(s.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>The app name without the publisher's words: "Mozilla Firefox" by "Mozilla" → "firefox".</summary>
    public static string ProductKey(AppIdentity app)
    {
        var pub = new HashSet<string>(Tokens(app.Publisher), StringComparer.Ordinal);
        if (pub.Count == 0) return Key(app.Name);
        return string.Concat(Tokens(app.Name).Where(t => !pub.Contains(t)));
    }

    /// <summary>Keys too generic to identify an app on their own ("launcher", "main", "temp"…).</summary>
    public static bool IsGenericKey(string key) => key.Length < 3 || CommonProductWords.Contains(key) || NeverMatch.Contains(key);

    /// <summary>
    /// True only for a strong match: the folder's key equals the app's key, the app's key without
    /// the publisher's words, or the install folder's key. Shared vendors, infrastructure names and generic
    /// words never match, on either side. An install-folder-name match needs 6+ letters unless the folder
    /// sits inside the app's vendor folder (<paramref name="underVendorFolder"/>).
    /// </summary>
    public static bool IsStrongMatch(string? folderName, AppIdentity app, bool underVendorFolder = false)
    {
        if (IsInfrastructure(folderName) || IsSharedVendor(folderName)) return false;
        var f = Key(folderName);
        if (IsGenericKey(f)) return false;

        var name = Key(app.Name);
        if (!IsGenericKey(name))
        {
            if (f == name) return true;
            // "Python311" for "Python": only when the remaining name is long enough to be specific
            if (name.Length >= 4 && TrimDigits(f) == name) return true;
        }
        var nameNoDigits = TrimDigits(name);
        if (nameNoDigits.Length >= 5 && !IsGenericKey(nameNoDigits) && f == nameNoDigits) return true;

        var product = ProductKey(app);
        if (product.Length >= 4 && !IsGenericKey(product) && f == product) return true;

        if (!string.IsNullOrWhiteSpace(app.InstallFolderName) && !IsInfrastructure(app.InstallFolderName) && !IsSharedVendor(app.InstallFolderName))
        {
            var inst = Key(app.InstallFolderName);
            if (inst.Length >= (underVendorFolder ? 4 : 6) && !IsGenericKey(inst) && f == inst) return true;
        }
        return false;
    }

    /// <summary>True when the name strongly matches any of <paramref name="others"/> (other installed apps, versions or editions).</summary>
    public static bool BelongsToAnother(string? folderName, IEnumerable<AppIdentity> others, bool underVendorFolder = false) =>
        others.Any(o => IsStrongMatch(folderName, o, underVendorFolder));

    /// <summary>
    /// True when the folder is the app's vendor folder (by publisher, or the first word of the app name),
    /// so its subfolders are worth checking. "Google" for "Google Chrome", "Mozilla" for publisher "Mozilla".
    /// </summary>
    public static bool IsVendorFolder(string? folderName, AppIdentity app)
    {
        var f = Key(folderName);
        if (f.Length < 2 || IsInfrastructure(folderName) && !IsSharedVendor(folderName)) return false;
        var pub = Key(app.Publisher);
        if (pub.Length >= 2 && f == pub) return true;
        var pubTokens = Tokens(app.Publisher);
        if (pubTokens.Count > 0 && pubTokens[0].Length >= 3 && f == pubTokens[0]) return true; // "Mozilla" for "Mozilla Foundation"
        var nameTokens = Tokens(app.Name);
        return nameTokens.Count > 1 && nameTokens[0].Length >= 3 && f == nameTokens[0];
    }

    /// <summary>
    /// A vendor folder (or registry key) may be offered as a whole only when it isn't a shared vendor, it has at
    /// least one child, every child belongs to the app, and it holds nothing loose: no files besides desktop.ini
    /// (for a registry key: no values at all). Otherwise only its matching subfolders are offered.
    /// </summary>
    /// <param name="looseEntries">Files directly in the folder, or value names of the key ("" = default value).</param>
    public static bool CanOfferWholeVendorFolder(string? folderName, AppIdentity app, IEnumerable<string> childFolderNames, IEnumerable<string> looseEntries)
    {
        if (IsSharedVendor(folderName) || IsInfrastructure(folderName)) return false;
        if (!IsVendorFolder(folderName, app)) return false;
        if (looseEntries.Any(e => !e.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))) return false;
        var children = childFolderNames.ToList();
        return children.Count > 0 && children.All(c => IsStrongMatch(c, app, underVendorFolder: true));
    }
}
