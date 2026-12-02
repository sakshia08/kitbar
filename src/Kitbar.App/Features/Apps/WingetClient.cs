// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Text;
using Kitbar.App.Services;
using Kitbar.Core.Packages;

namespace Kitbar.App.Features.Apps;

/// <summary>Exit code plus everything winget printed (cleaned lines).</summary>
public sealed record WingetResult(int ExitCode, IReadOnlyList<string> Lines)
{
    public bool Ok => ExitCode == 0 || ExitCode == WingetParser.RebootRequiredToFinish;
    public bool NeedsRestart => ExitCode == WingetParser.RebootRequiredToFinish;
    public string Error => WingetParser.ErrorLine(Lines, ExitCode);
}

public sealed class WingetException(string message, int exitCode = 0) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
}

/// <summary>
/// Runs winget.exe hidden, off the UI thread, with UTF-8 output. Read commands return parsed tables;
/// install / upgrade / uninstall stream their output lines and return a <see cref="WingetResult"/>.
/// Cancelling kills winget and everything it started.
/// </summary>
public static class WingetClient
{
    /// <summary>Microsoft Store page of "App Installer", which ships winget.</summary>
    public const string AppInstallerStoreLink = "ms-windows-store://pdp/?productid=9NBLGGH4NNS1";

    private static readonly string[] Agreements = ["--accept-source-agreements", "--disable-interactivity"];
    private const int InvalidArguments = unchecked((int)0x8A150002);
    private static readonly TimeSpan LookupMaxAge = TimeSpan.FromMinutes(5);
    private static readonly object Gate = new();
    private static string? _cached;
    private static DateTime _lookedUpUtc = DateTime.MinValue;
    private static Task<string?>? _refresh;

    /// <summary>Raised (on a worker thread) when winget appears or disappears after a lookup.</summary>
    public static event Action? AvailabilityChanged;

    /// <summary>
    /// Cheap and safe on the UI thread: answers from the cached lookup and refreshes it in the background when it's
    /// stale (walking PATH can hang on network folders). Before the first lookup finishes it only checks the
    /// App Installer alias on the local disk.
    /// </summary>
    public static bool IsAvailable
    {
        get
        {
            bool stale;
            string? path;
            lock (Gate) { path = _cached; stale = DateTime.UtcNow - _lookedUpUtc > LookupMaxAge; }
            if (stale) _ = RefreshAsync();
            if (path is not null) return true;
            if (_lookedUpUtc == DateTime.MinValue)
            {
                try { return File.Exists(AliasPath); } catch (Exception) { return false; }
            }
            return false;
        }
    }

    /// <summary>The last path found, without touching the disk.</summary>
    public static string? CachedPath { get { lock (Gate) return _cached; } }

    /// <summary>Looks for winget again off the UI thread ("Check again", feature start).</summary>
    public static Task<string?> RefreshAsync()
    {
        lock (Gate)
        {
            if (_refresh is { IsCompleted: false } running) return running;
            _refresh = Task.Run(() =>
            {
                var found = Locate();
                bool changed;
                lock (Gate)
                {
                    changed = !string.Equals(found, _cached, StringComparison.OrdinalIgnoreCase);
                    _cached = found;
                    _lookedUpUtc = DateTime.UtcNow;
                }
                if (changed)
                {
                    try { AvailabilityChanged?.Invoke(); }
                    catch (Exception ex) { Log.Error("winget availability handler failed", ex); }
                }
                return found;
            });
            return _refresh;
        }
    }

    /// <summary>Path to winget.exe; may walk PATH, so call it off the UI thread.</summary>
    public static string? Find()
    {
        string? path;
        bool fresh;
        lock (Gate) { path = _cached; fresh = DateTime.UtcNow - _lookedUpUtc <= LookupMaxAge; }
        if (path is not null && fresh) return path;
        return RefreshAsync().GetAwaiter().GetResult();
    }

    private static string AliasPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");

    private static string? Locate()
    {
        try
        {
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var p = Path.Combine(dir.Trim().Trim('"'), "winget.exe");
                    if (File.Exists(p)) return p;
                }
                catch (ArgumentException) { }
            }
            // The App Installer execution alias; File.Exists sees the (zero-byte) alias file.
            if (File.Exists(AliasPath)) return AliasPath;
        }
        catch (Exception ex) { Log.Error("Looking for winget failed", ex); }
        return null;
    }

    /// <summary>Runs winget with <paramref name="args"/>. <paramref name="onLine"/> gets each readable line (any thread).</summary>
    public static async Task<WingetResult> RunAsync(IReadOnlyList<string> args, Action<string>? onLine = null, CancellationToken ct = default)
    {
        var exe = Find() ?? throw new WingetException("winget isn't installed. Get \"App Installer\" from the Microsoft Store.");
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Log.Info("winget " + string.Join(' ', args));

        var lines = new List<string>();
        using var p = Process.Start(psi) ?? throw new WingetException("winget did not start");
        try { p.StandardInput.Close(); } catch (IOException) { } // never wait for keyboard input
        void OnData(string? data)
        {
            if (data is null) return;
            // The reader already splits on \r, so spinner frames arrive as their own short lines.
            foreach (var line in WingetParser.CleanLines(data))
            {
                lock (lines) { if (lines.Count < 20000) lines.Add(line); }
                if (line.Length > 0 && line.Any(char.IsLetter)) onLine?.Invoke(line.Trim());
            }
        }
        p.OutputDataReceived += (_, e) => OnData(e.Data);
        p.ErrorDataReceived += (_, e) => OnData(e.Data);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try { await p.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
            catch (Exception ex) { Log.Error("Stopping winget failed", ex); }
            throw;
        }
        p.WaitForExit(); // flush the async readers
        List<string> copy;
        lock (lines) copy = [.. lines];
        if (p.ExitCode != 0) Log.Info($"winget exited with 0x{unchecked((uint)p.ExitCode):X8}: {WingetParser.ErrorLine(copy, p.ExitCode)}");
        return new WingetResult(p.ExitCode, copy);
    }

    private static async Task<List<WingetPackage>> TableAsync(List<string> args, CancellationToken ct)
    {
        var r = await RunAsync(args, null, ct).ConfigureAwait(false);
        var packages = WingetParser.ParseTable(r.Lines);
        if (r.ExitCode != 0 && r.ExitCode != WingetParser.NoPackagesFound && packages.Count == 0)
            throw new WingetException(r.Error, r.ExitCode);
        return packages;
    }

    public static Task<List<WingetPackage>> SearchAsync(string query, CancellationToken ct = default) =>
        TableAsync(["search", "--query", query, .. Agreements], ct);

    public static async Task<List<WingetPackage>> ListInstalledAsync(CancellationToken ct = default) =>
        await ResolveIdsAsync(await TableAsync(["list", .. Agreements], ct).ConfigureAwait(false), ct).ConfigureAwait(false);

    public static async Task<List<WingetPackage>> ListUpgradesAsync(bool includeUnknown, CancellationToken ct = default)
    {
        List<string> args = ["list", "--upgrade-available", .. Agreements];
        if (includeUnknown) args.Add("--include-unknown");
        List<WingetPackage> packages;
        try { packages = await TableAsync(args, ct).ConfigureAwait(false); }
        catch (WingetException ex) when (ex.ExitCode == InvalidArguments)
        {
            // winget before 1.6 has no "list --upgrade-available"; plain "upgrade" prints the same table.
            args[0] = "upgrade";
            args.Remove("--upgrade-available");
            packages = await TableAsync(args, ct).ConfigureAwait(false);
        }
        return await ResolveIdsAsync(packages.Where(p => p.Available is not null).ToList(), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// winget shortens cells to the console width. Redirected output from current versions isn't cut, but older
    /// ones cut Ids with "…"; <c>winget export</c> writes exact Ids for everything that came from a source.
    /// </summary>
    private static async Task<List<WingetPackage>> ResolveIdsAsync(List<WingetPackage> packages, CancellationToken ct)
    {
        if (!packages.Any(p => p.IdTruncated)) return packages;
        var file = Path.Combine(Path.GetTempPath(), $"kitbar-winget-{Guid.NewGuid():N}.json");
        try
        {
            await RunAsync(["export", "-o", file, "--include-versions", .. Agreements], null, ct).ConfigureAwait(false);
            if (!File.Exists(file)) return packages;
            var entries = WingetParser.ParseExport(await File.ReadAllTextAsync(file, ct).ConfigureAwait(false));
            return WingetParser.ResolveTruncatedIds(packages, entries.Select(e => e.Id));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("winget export failed", ex);
            return packages;
        }
        finally { try { File.Delete(file); } catch (Exception) { } }
    }

    /// <summary>What to tell the user when an Id winget cut short ("Foo.Ba…") couldn't be recovered.</summary>
    public static string TruncatedIdMessage(string name) =>
        $"winget shortened the Id of \"{name}\", so Kitbar can't be sure which package it is. " +
        "Search for its full name in \"Search & install\" and use the result from there.";

    /// <summary>"--id X -e". Refuses Ids winget cut short: a partial Id could match a different package.</summary>
    private static List<string> Target(string id, string? source)
    {
        if (id.EndsWith(WingetParser.Ellipsis)) throw new WingetException(TruncatedIdMessage(id));
        List<string> a = ["--id", id, "-e"];
        if (source is "winget" or "msstore") { a.Add("--source"); a.Add(source); }
        return a;
    }

    public static Task<WingetResult> InstallAsync(string id, string? source, Action<string>? onLine, CancellationToken ct = default) =>
        RunAsync(["install", .. Target(id, source), "--silent", "--accept-package-agreements", .. Agreements], onLine, ct);

    public static Task<WingetResult> UpgradeAsync(string id, string? source, Action<string>? onLine, CancellationToken ct = default) =>
        RunAsync(["upgrade", .. Target(id, source), "--silent", "--accept-package-agreements", .. Agreements], onLine, ct);

    public static Task<WingetResult> UninstallAsync(string id, Action<string>? onLine, CancellationToken ct = default) =>
        RunAsync(["uninstall", .. Target(id, null), "--silent", .. Agreements], onLine, ct);

    /// <summary>Opens the Store page for App Installer.</summary>
    public static void OpenStorePage()
    {
        try { Process.Start(new ProcessStartInfo(AppInstallerStoreLink) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Opening the Store failed", ex); }
    }
}
