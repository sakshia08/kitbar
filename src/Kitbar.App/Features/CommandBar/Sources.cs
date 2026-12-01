// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Text;
using Kitbar.App.Interop;
using Kitbar.App.Services;

namespace Kitbar.App.Features.CommandBar;

public sealed record AppEntry(string Name, string ParsingPath);

/// <summary>
/// Every app in the Start menu, Store apps included, read from the shell's "AppsFolder" on an STA thread.
/// Launching goes through explorer so packaged apps start correctly.
/// </summary>
internal sealed class AppIndex
{
    /// <summary>One index for the whole app (Command Bar, radial menu, quick panel).</summary>
    public static AppIndex Shared { get; } = new();

    private List<AppEntry> _apps = [];
    private DateTime _loadedAt = DateTime.MinValue;
    private int _loading;

    public IReadOnlyList<AppEntry> Apps
    {
        get
        {
            if (DateTime.UtcNow - _loadedAt > TimeSpan.FromMinutes(10)) Refresh();
            return _apps;
        }
    }

    public void Refresh()
    {
        if (Interlocked.Exchange(ref _loading, 1) == 1) return;
        var t = new Thread(() =>
        {
            try
            {
                var list = new List<AppEntry>();
                var shellType = Type.GetTypeFromProgID("Shell.Application")!;
                dynamic shell = Activator.CreateInstance(shellType)!;
                dynamic folder = shell.NameSpace("shell:AppsFolder");
                foreach (dynamic item in folder.Items())
                {
                    string name = item.Name;
                    string path = item.Path;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path)) continue;
                    if (name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(new AppEntry(name, path));
                }
                _apps = list.DistinctBy(a => a.Name).OrderBy(a => a.Name).ToList();
                _loadedAt = DateTime.UtcNow;
                Log.Info($"Command Bar indexed {_apps.Count} apps");
            }
            catch (Exception ex) { Log.Error("App index failed", ex); }
            finally { Interlocked.Exchange(ref _loading, 0); }
        }) { IsBackground = true, Name = "Kitbar app index" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    public static void Launch(AppEntry app) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"shell:AppsFolder\\{app.ParsingPath}\"") { UseShellExecute = true });
}

public sealed record OpenWindow(IntPtr Handle, string Title, string Process);

internal static class WindowList
{
    /// <summary>Top-level windows a person would Alt+Tab to.</summary>
    public static List<OpenWindow> Read()
    {
        var list = new List<OpenWindow>();
        var self = (uint)Environment.ProcessId;
        Native.EnumWindows((hwnd, _) =>
        {
            if (!Native.IsWindowVisible(hwnd) || Native.GetWindow(hwnd, Native.GW_OWNER) != IntPtr.Zero) return true;
            var ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            if ((ex & Native.WS_EX_TOOLWINDOW) != 0 || WindowInfo.IsCloaked(hwnd) || WindowInfo.IsShellWindow(hwnd)) return true;
            var title = WindowInfo.Title(hwnd);
            if (title.Length == 0) return true;
            Native.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == self) return true;
            list.Add(new OpenWindow(hwnd, title, WindowInfo.ProcessNameOf(hwnd) ?? ""));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static void Activate(IntPtr hwnd)
    {
        if (Native.IsIconic(hwnd)) Native.ShowWindow(hwnd, Native.SW_RESTORE);
        Native.SetForegroundWindow(hwnd);
    }
}
