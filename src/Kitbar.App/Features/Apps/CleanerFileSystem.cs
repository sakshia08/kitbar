// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Security.Principal;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Microsoft.Win32.SafeHandles;
using Kitbar.Core.Cleanup;

namespace Kitbar.App.Features.Apps;

/// <summary>
/// Disk helpers shared by the Cleaner and the Uninstaller. Walking never follows junctions or symlinks,
/// and the only ways anything leaves the disk are <see cref="SecureDelete"/> (guarded, handle-verified, cache
/// files and empty cache folders only) and <see cref="Recycle"/> (guarded, to the Recycle Bin, never permanent).
/// </summary>
internal static class CleanupFs
{
    public enum Outcome { Done, Skipped, Failed }

    public static bool IsReparsePoint(FileSystemInfo info)
    {
        try { return (info.Attributes & FileAttributes.ReparsePoint) != 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; } // unknown = treat as unsafe
    }

    public static bool IsElevated
    {
        get
        {
            try { using var id = WindowsIdentity.GetCurrent(); return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); }
            catch (Exception) { return false; }
        }
    }

    private static readonly EnumerationOptions OneLevel = new()
    {
        RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = 0, ReturnSpecialDirectories = false,
    };

    /// <summary>Immediate subfolders that aren't junctions/symlinks. Empty when unreadable.</summary>
    public static List<DirectoryInfo> SubDirs(string path)
    {
        try
        {
            var d = new DirectoryInfo(path);
            if (!d.Exists || IsReparsePoint(d)) return [];
            return d.EnumerateDirectories("*", OneLevel).Where(x => !IsReparsePoint(x)).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return []; }
    }

    /// <summary>
    /// Every regular file below <paramref name="root"/>. Does not enter (or return) reparse points; a root that
    /// is itself a reparse point yields nothing. <paramref name="unreadable"/> is set when the root can't be listed.
    /// </summary>
    public static IEnumerable<FileInfo> Files(string root, CancellationToken ct, Action? unreadable = null)
    {
        DirectoryInfo start;
        try
        {
            start = new DirectoryInfo(root);
            if (!start.Exists || IsReparsePoint(start)) yield break;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { yield break; }

        var stack = new Stack<DirectoryInfo>();
        stack.Push(start);
        bool first = true;
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            var files = new List<FileInfo>();
            try
            {
                foreach (var e in dir.EnumerateFileSystemInfos("*", OneLevel))
                {
                    if (IsReparsePoint(e)) continue;
                    if (e is DirectoryInfo sub) stack.Push(sub);
                    else if (e is FileInfo f) files.Add(f);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                if (first) unreadable?.Invoke();
            }
            first = false;
            foreach (var f in files) yield return f;
        }
    }

    public static (long Bytes, int Files) Size(string root, CancellationToken ct)
    {
        long bytes = 0; int count = 0;
        foreach (var f in Files(root, ct))
        {
            try { bytes += f.Length; count++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return (bytes, count);
    }

    // ---- Handle-based deletion: what gets deleted is exactly what was checked, even if a folder on the way
    //      is swapped for a junction between the scan and the delete.

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, [Out] char[] buffer, uint size, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_BASIC_INFO { public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime; public uint FileAttributes; }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_STANDARD_INFO { public long AllocationSize, EndOfFile; public uint NumberOfLinks; public byte DeletePending, Directory; }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out FILE_BASIC_INFO info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out FILE_STANDARD_INFO info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, ref uint flags, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, ref byte deleteFile, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathNameW(string shortPath, [Out] char[] buffer, uint size);

    private const uint DELETE = 0x10000, FILE_READ_ATTRIBUTES = 0x80;
    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000, FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    private const int FileBasicInfo = 0, FileStandardInfo = 1, FileDispositionInfo = 4, FileDispositionInfoEx = 21;
    private const uint FILE_DISPOSITION_FLAG_DELETE = 0x1, FILE_DISPOSITION_FLAG_POSIX_SEMANTICS = 0x2;

    /// <summary>Opens the item itself (never a link's target) without blocking other readers/writers.</summary>
    private static SafeFileHandle Open(string path, uint access) =>
        CreateFileW(path, access, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open,
            FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);

    /// <summary>Where an open handle really is, as "C:\…" in long form; null for network/volume paths or on failure.</summary>
    private static string? FinalPath(SafeFileHandle h)
    {
        var buf = new char[1024];
        uint n = GetFinalPathNameByHandleW(h, buf, (uint)buf.Length, 0);
        if (n >= buf.Length)
        {
            buf = new char[n + 1];
            n = GetFinalPathNameByHandleW(h, buf, (uint)buf.Length, 0);
        }
        if (n == 0 || n >= buf.Length) return null;
        var s = new string(buf, 0, (int)n);
        if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return null;
        if (s.StartsWith(@"\\?\", StringComparison.Ordinal)) s = s[4..];
        return PathRules.Normalize(s);
    }

    /// <summary>
    /// Full, long-form path: "C:\Users\SAKSHI~1\AppData" → "C:\Users\Sakshi Kumar\AppData". Relative paths give null.
    /// Used as the <see cref="DeletionGuard"/> expander so 8.3 names can't alias protected folders.
    /// </summary>
    public static string? Expand(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        if (!full.Contains('~')) return full;
        var existing = full;
        var tail = new Stack<string>();
        while (!File.Exists(existing) && !Directory.Exists(existing))
        {
            var parent = Path.GetDirectoryName(existing);
            if (parent is null) return full;
            tail.Push(Path.GetFileName(existing));
            existing = parent;
        }
        var buf = new char[32768];
        uint n = GetLongPathNameW(existing, buf, (uint)buf.Length);
        var head = n == 0 || n >= buf.Length ? existing : new string(buf, 0, (int)n);
        while (tail.Count > 0) head = Path.Combine(head, tail.Pop());
        return head;
    }

    /// <summary>The real location of a root folder (resolved once per clean). Null when unreadable, not a folder, or a link.</summary>
    public static string? ResolveRoot(string root)
    {
        using var h = Open(root, FILE_READ_ATTRIBUTES);
        if (h.IsInvalid) return null;
        if (!GetFileInformationByHandleEx(h, FileBasicInfo, out FILE_BASIC_INFO b, (uint)Marshal.SizeOf<FILE_BASIC_INFO>())) return null;
        var attrs = (FileAttributes)b.FileAttributes;
        if ((attrs & FileAttributes.ReparsePoint) != 0 || (attrs & FileAttributes.Directory) == 0) return null;
        return FinalPath(h);
    }

    private static Outcome Classify(int error, string path)
    {
        // not found, access denied, sharing/lock violation, directory not empty: skip quietly
        if (error is 2 or 3 or 5 or 32 or 33 or 145) return Outcome.Skipped;
        Log.Info($"Cleaner couldn't delete {path} (Win32 error {error})");
        return Outcome.Failed;
    }

    /// <summary>
    /// Permanently deletes one cache/temp file (or, with <paramref name="directory"/>, one empty folder) through a
    /// handle: opens the item itself, checks it isn't a link, is the expected kind, is old enough, and that its real
    /// location is still strictly inside <paramref name="resolvedRoot"/> and allowed by the guard — then marks
    /// exactly that handle for deletion. Files in use come back as Skipped. Non-empty folders are never deleted.
    /// </summary>
    public static Outcome SecureDelete(string path, bool directory, string resolvedRoot, DeletionGuard guard, TimeSpan minAge, out long freed)
    {
        freed = 0;
        if (guard.Check(path) is { } why) { Log.Info($"Cleaner refused {path}: {why}"); return Outcome.Failed; }
        try
        {
            using var h = Open(path, DELETE | FILE_READ_ATTRIBUTES);
            if (h.IsInvalid) return Classify(Marshal.GetLastPInvokeError(), path);
            if (!GetFileInformationByHandleEx(h, FileBasicInfo, out FILE_BASIC_INFO basic, (uint)Marshal.SizeOf<FILE_BASIC_INFO>()))
                return Outcome.Skipped;
            var attrs = (FileAttributes)basic.FileAttributes;
            if ((attrs & FileAttributes.ReparsePoint) != 0) return Outcome.Skipped;
            if (((attrs & FileAttributes.Directory) != 0) != directory) return Outcome.Skipped;
            if (!directory && (attrs & FileAttributes.ReadOnly) != 0) return Outcome.Skipped; // someone meant to keep it
            if (!CleanRules.IsOldEnough(DateTime.FromFileTimeUtc(basic.LastWriteTime), DateTime.UtcNow, minAge)) return Outcome.Skipped;

            var final = FinalPath(h);
            if (final is null || !PathRules.IsStrictlyInside(final, resolvedRoot) || guard.Check(final) is not null)
            {
                Log.Info($"Cleaner refused {path}: it really is at {final ?? "?"}, outside {resolvedRoot}");
                return Outcome.Failed;
            }
            long size = 0;
            if (!directory && GetFileInformationByHandleEx(h, FileStandardInfo, out FILE_STANDARD_INFO st, (uint)Marshal.SizeOf<FILE_STANDARD_INFO>()))
                size = st.EndOfFile;

            uint flags = FILE_DISPOSITION_FLAG_DELETE | FILE_DISPOSITION_FLAG_POSIX_SEMANTICS;
            if (!SetFileInformationByHandle(h, FileDispositionInfoEx, ref flags, sizeof(uint)))
            {
                int err = Marshal.GetLastPInvokeError();
                if (err is not (1 or 50 or 87 or 124)) return Classify(err, path); // only fall back when Ex isn't supported
                byte delete = 1;
                if (!SetFileInformationByHandle(h, FileDispositionInfo, ref delete, 1)) return Classify(Marshal.GetLastPInvokeError(), path);
            }
            freed = size;
            return Outcome.Done; // removed when the handle closes
        }
        catch (Exception ex)
        {
            Log.Error($"Cleaner couldn't delete {path}", ex);
            return Outcome.Failed;
        }
    }

    /// <summary>Removes now-empty folders below <paramref name="root"/> (never the root), deepest first, only if old enough.</summary>
    public static void PruneEmptyDirs(string root, string resolvedRoot, DeletionGuard guard, TimeSpan minAge, CancellationToken ct)
    {
        var all = new List<DirectoryInfo>();
        var stack = new Stack<DirectoryInfo>(SubDirs(root));
        while (stack.Count > 0 && all.Count < 20000)
        {
            ct.ThrowIfCancellationRequested();
            var d = stack.Pop();
            all.Add(d);
            foreach (var s in SubDirs(d.FullName)) stack.Push(s);
        }
        foreach (var d in all.OrderByDescending(d => d.FullName.Length))
            SecureDelete(d.FullName, directory: true, resolvedRoot, guard, minAge, out _);
    }

    // ---- Recycle Bin

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, [Out] char[] volumeName, int size);

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;

    /// <summary>
    /// Moves a file or folder to the Recycle Bin. Never deletes permanently: if the Recycle Bin can't take the
    /// item (no bin on that drive, bin turned off, too big, paths too long), it is left in place and reported.
    /// Right before the move, every folder from the allowed root down to the item is re-checked for links, and
    /// the item's real location must be exactly the checked path.
    /// </summary>
    public static Outcome Recycle(string path, DeletionGuard guard, out string? error)
    {
        error = guard.Check(path);
        if (error is not null) { Log.Info($"Recycle refused {path}: {error}"); return Outcome.Failed; }
        var target = guard.Prepare(path)!;
        var root = guard.MatchingRoot(target);
        if (root is null) { error = "outside the allowed folders"; return Outcome.Failed; }

        try
        {
            // 1. No junction/symlink anywhere between the root and the item.
            var cur = root;
            var chain = new List<string> { root };
            foreach (var seg in target[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
                chain.Add(cur = Path.Combine(cur, seg));
            foreach (var c in chain)
            {
                if (!File.Exists(c) && !Directory.Exists(c)) return Outcome.Done; // already gone
                if ((File.GetAttributes(c) & FileAttributes.ReparsePoint) != 0)
                {
                    error = PathRules.SamePath(c, target) ? "is a link to somewhere else" : $"{c} is a link to somewhere else";
                    return Outcome.Failed;
                }
            }

            // 2. Its real location is exactly what we checked.
            using (var h = Open(target, FILE_READ_ATTRIBUTES))
            {
                if (h.IsInvalid) { error = "in use or needs administrator"; return Outcome.Skipped; }
                var final = FinalPath(h);
                if (!PathRules.SamePath(final, target)) { error = $"really is at {final ?? "?"}"; Log.Info($"Recycle refused {target}: {error}"); return Outcome.Failed; }
            }

            // 3. The Recycle Bin must be able to take it, or Windows would delete it permanently.
            bool isDir = Directory.Exists(target);
            long size = 0; int longestRelative = 0;
            if (isDir)
                foreach (var f in Files(target, CancellationToken.None))
                {
                    try { size += f.Length; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    longestRelative = Math.Max(longestRelative, f.FullName.Length - target.Length);
                }
            else size = new FileInfo(target).Length;
            if (RecycleBlocker(target, size, longestRelative) is { } why)
            {
                error = $"left in place: {why}";
                Log.Info($"Recycle of {target} skipped: {why}");
                return Outcome.Skipped;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return Outcome.Skipped;
        }

        int rc = 0; bool aborted = false;
        RunSta(() =>
        {
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = target + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
            };
            rc = SHFileOperation(ref op);
            aborted = op.fAnyOperationsAborted;
        });
        if (!File.Exists(target) && !Directory.Exists(target)) return Outcome.Done;
        error = aborted ? "cancelled" : rc == 0 ? "some files are in use" : $"in use or needs administrator (code 0x{rc:X})";
        Log.Info($"Recycle of {target} incomplete: {error}");
        return Outcome.Skipped;
    }

    /// <summary>Why the Recycle Bin of the item's drive can't take it, or null.</summary>
    private static string? RecycleBlocker(string target, long size, int longestRelative)
    {
        var root = Path.GetPathRoot(target);
        if (root is null) return "unknown drive";
        bool fixedDrive; long total;
        try { var di = new DriveInfo(root); fixedDrive = di.DriveType == DriveType.Fixed; total = di.TotalSize; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return "can't read the drive"; }

        var info = new Native.SHQUERYRBINFO { cbSize = Marshal.SizeOf<Native.SHQUERYRBINFO>() };
        bool available = Native.SHQueryRecycleBin(root, ref info) == 0;

        const string Policies = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
        bool off = PolicyValue(Policies, "NoRecycleFiles") == 1;
        long capacity = total / 20; // Windows' default is about 5 % of the drive; assume no more
        if (PolicyValue(Policies, "RecycleBinSize") is int pct and > 0 and <= 100) capacity = total / 100 * pct;
        else if (VolumeGuid(root) is { } guid)
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{guid}");
                if (k?.GetValue("NukeOnDelete") is int nuke && nuke == 1) off = true;
                if (k?.GetValue("MaxCapacity") is int mb && mb > 0) capacity = mb * (1L << 20);
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException) { }
        }
        return RecycleRules.CannotRecycleReason(fixedDrive, available, off, capacity, size, target.Length, longestRelative);
    }

    private static int? PolicyValue(string key, string name)
    {
        foreach (var hive in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
        {
            try
            {
                using var k = hive.OpenSubKey(key);
                if (k?.GetValue(name) is int v) return v;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    /// <summary>"C:\" → "{volume-guid}" (as used under Explorer\BitBucket\Volume).</summary>
    private static string? VolumeGuid(string root)
    {
        var buf = new char[64];
        if (!GetVolumeNameForVolumeMountPointW(root, buf, buf.Length)) return null;
        var name = new string(buf).TrimEnd('\0');
        int open = name.IndexOf('{'), close = name.IndexOf('}');
        return open >= 0 && close > open ? name[open..(close + 1)] : null;
    }

    /// <summary>Shell calls behave best on an STA thread.</summary>
    public static void RunSta(Action action)
    {
        Exception? failure = null;
        var t = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (failure is not null) throw new InvalidOperationException(failure.Message, failure);
    }

    // ---- Known folders

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

    public static string? KnownFolder(Guid id)
    {
        if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var p) != 0) return null;
        try { return Marshal.PtrToStringUni(p); }
        finally { Marshal.FreeCoTaskMem(p); }
    }

    public static readonly Guid Downloads = new("374DE290-123F-4565-9164-39C4925E467B");
    public static readonly Guid LocalLow = new("A520A1A4-1780-4FF6-BD18-167343C5AF16");

    private static string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f, Environment.SpecialFolderOption.DoNotVerify);

    /// <summary>The user's personal folders and Kitbar's own folders: nothing inside them, or containing them, is ever removed.</summary>
    public static List<string> PersonalFolders(string? dataDir)
    {
        var list = new List<string?>
        {
            F(Environment.SpecialFolder.MyDocuments), F(Environment.SpecialFolder.Desktop), F(Environment.SpecialFolder.DesktopDirectory),
            F(Environment.SpecialFolder.MyPictures), F(Environment.SpecialFolder.MyVideos), F(Environment.SpecialFolder.MyMusic),
            F(Environment.SpecialFolder.CommonDocuments), F(Environment.SpecialFolder.CommonDesktopDirectory),
            F(Environment.SpecialFolder.CommonPictures), F(Environment.SpecialFolder.CommonVideos), F(Environment.SpecialFolder.CommonMusic),
            F(Environment.SpecialFolder.Favorites), KnownFolder(Downloads),
            Environment.GetEnvironmentVariable("OneDrive"), Environment.GetEnvironmentVariable("OneDriveConsumer"),
            Environment.GetEnvironmentVariable("OneDriveCommercial"),
            Path.Combine(F(Environment.SpecialFolder.UserProfile), "Saved Games"),
            AppContext.BaseDirectory, dataDir,
        };
        return list.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.TrimEnd('\\')).ToList();
    }
}
