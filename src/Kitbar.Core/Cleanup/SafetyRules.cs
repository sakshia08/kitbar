// SPDX-License-Identifier: GPL-3.0-or-later
namespace Kitbar.Core.Cleanup;

public enum InstallFolderOffer { No, Unticked, Ticked }

/// <summary>What we found out about an uninstalled app's leftover install folder.</summary>
/// <param name="InStandardRoot">Below Program Files, Program Files (x86) or %LOCALAPPDATA%\Programs.</param>
/// <param name="NameMatches">The folder's name strongly matches the app's name (not just "it's the InstallLocation").</param>
/// <param name="UninstallerInside">The app's uninstaller or icon lived inside the folder.</param>
/// <param name="ModifiedAfterInstall">Some file changed after the install day (only known when InstallDate is).</param>
/// <param name="UnrelatedTopLevelEntries">Top-level items that look like a person's own files.</param>
/// <param name="LooksLikeProject">Holds a source-control folder or a project file: someone's work, not an app.</param>
public sealed record InstallFolderFacts(
    bool InStandardRoot, bool NameMatches, bool UninstallerInside, bool StillInstalled, bool IsStoreApp,
    bool ModifiedAfterInstall, int UnrelatedTopLevelEntries, bool LooksLikeProject);

public static class InstallFolderRules
{
    /// <summary>More of these than this and the folder is treated as someone's data, not an install folder.</summary>
    public const int MaxUnrelatedEntries = 3;

    private static readonly HashSet<string> UserFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp", ".pdf", ".rtf", ".md", ".csv",
        ".psd", ".ai", ".svg", ".jpg", ".jpeg", ".heic", ".raw", ".cr2", ".nef", ".gif", ".bmp", ".tif", ".tiff",
        ".mp4", ".mov", ".avi", ".mkv", ".mp3", ".wav", ".flac", ".m4a", ".zip", ".7z", ".rar",
        ".py", ".js", ".ts", ".cs", ".cpp", ".c", ".h", ".java", ".go", ".rs", ".kt", ".swift", ".ipynb", ".rb", ".php",
        ".blend", ".kdbx", ".pst", ".ost", ".one", ".sqlite",
    };

    private static readonly HashSet<string> ProjectMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".hg", ".vs", ".idea", ".vscode", "node_modules", "Cargo.toml", "pyproject.toml", "go.mod",
        "pom.xml", "build.gradle", "package.json", "CMakeLists.txt", "Makefile",
    };

    /// <summary>True for a top-level item that looks like a person's own file or folder.</summary>
    public static bool IsUserContent(string name, bool isDirectory)
    {
        if (isDirectory)
            return name is "Documents" or "Projects" or "Photos" or "Pictures" or "Videos" or "Music" or "Desktop" or "Downloads" or "src"
                || ProjectMarkers.Contains(name);
        return UserFileExtensions.Contains(Path.GetExtension(name));
    }

    /// <summary>True for an item that marks a code project (".git", "*.sln", "package.json"…).</summary>
    public static bool IsProjectMarker(string name) =>
        ProjectMarkers.Contains(name)
        || name.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".vcxproj", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Offered at all? Ticked by default? Only a folder in a standard install root whose name matches, which held
    /// the uninstaller, and that nothing touched after the install day is ticked. Outside the standard roots it
    /// needs both the name match and the uninstaller inside just to be offered, and is never ticked.
    /// </summary>
    public static InstallFolderOffer Decide(InstallFolderFacts f)
    {
        if (f.IsStoreApp || f.LooksLikeProject || f.UnrelatedTopLevelEntries > MaxUnrelatedEntries) return InstallFolderOffer.No;
        if (!f.InStandardRoot)
            return f.NameMatches && f.UninstallerInside && !f.ModifiedAfterInstall ? InstallFolderOffer.Unticked : InstallFolderOffer.No;
        if (!f.NameMatches && !f.UninstallerInside) return InstallFolderOffer.No;
        return f.NameMatches && f.UninstallerInside && !f.StillInstalled && !f.ModifiedAfterInstall
            ? InstallFolderOffer.Ticked
            : InstallFolderOffer.Unticked;
    }

    /// <summary>A file "changed after install" when it was written after the end of the install day.</summary>
    public static bool ChangedAfterInstall(DateTime lastWriteLocal, DateTime? installDate) =>
        installDate is { } d && lastWriteLocal > d.Date.AddDays(1);
}

/// <summary>When the Recycle Bin can't take an item, Windows would delete it permanently. We leave it in place instead.</summary>
public static class RecycleRules
{
    /// <summary>Windows' MAX_PATH; the item's path inside the bin must stay below it.</summary>
    public const int MaxPath = 260;
    /// <summary>Room taken by "C:\$Recycle.Bin\S-1-5-21-…-1001\$RXXXXXX" in place of the item's own folder.</summary>
    public const int BinPrefixAllowance = 80;

    /// <summary>Null when the item can go to the Recycle Bin, otherwise why it can't (so it must be left in place).</summary>
    /// <param name="longestRelativePath">Longest path of anything inside the item, relative to the item (0 for a file).</param>
    public static string? CannotRecycleReason(bool fixedDrive, bool binAvailable, bool binTurnedOff, long maxCapacityBytes,
        long itemBytes, int itemPathLength, int longestRelativePath)
    {
        if (!fixedDrive) return "this drive has no Recycle Bin";
        if (!binAvailable) return "this drive's Recycle Bin isn't available";
        if (binTurnedOff) return "the Recycle Bin is turned off for this drive";
        if (maxCapacityBytes <= 0 || itemBytes > maxCapacityBytes) return "too big for the Recycle Bin";
        if (itemPathLength >= MaxPath || BinPrefixAllowance + longestRelativePath >= MaxPath) return "path too long for the Recycle Bin";
        return null;
    }
}
