// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Kitbar.App.Interop;

namespace Kitbar.App.Services;

/// <summary>Cheap, cached lookups about windows (safe to call from the hook thread).</summary>
internal static class WindowInfo
{
    private static readonly ConcurrentDictionary<uint, (string Name, long At)> ProcessNames = new();

    public static IntPtr RootAt(int x, int y)
    {
        var hwnd = Native.WindowFromPoint(new Native.POINT { X = x, Y = y });
        return hwnd == IntPtr.Zero ? IntPtr.Zero : Native.GetAncestor(hwnd, Native.GA_ROOT);
    }

    public static string? ProcessNameOf(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        var now = Environment.TickCount64;
        if (ProcessNames.TryGetValue(pid, out var cached) && now - cached.At < 10_000) return cached.Name;
        string name;
        try { using var p = Process.GetProcessById((int)pid); name = p.ProcessName; }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
        ProcessNames[pid] = (name, now);
        return name;
    }

    private static readonly ConcurrentDictionary<uint, (bool Elevated, long At)> Elevation = new();
    private static readonly Lazy<bool> SelfElevated = new(() => IsProcessElevated((uint)Environment.ProcessId) == true);

    /// <summary>
    /// True when the window belongs to an elevated (admin) process while we aren't. Windows silently drops input we
    /// synthesize for such windows, so features must leave the original event alone there.
    /// </summary>
    public static bool IsProtectedFromUs(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || SelfElevated.Value) return false;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        var now = Environment.TickCount64;
        if (Elevation.TryGetValue(pid, out var c) && now - c.At < 10_000) return c.Elevated;
        bool elevated = IsProcessElevated(pid) ?? true; // can't even query it: treat as protected
        Elevation[pid] = (elevated, now);
        return elevated;
    }

    private static bool? IsProcessElevated(uint pid)
    {
        var process = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (process == IntPtr.Zero) return null;
        try
        {
            if (!OpenProcessToken(process, 0x8 /* TOKEN_QUERY */, out var token)) return null;
            try
            {
                return GetTokenInformation(token, 20 /* TokenElevation */, out int elevated, sizeof(int), out _) ? elevated != 0 : null;
            }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [System.Runtime.InteropServices.DllImport("advapi32.dll")] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [System.Runtime.InteropServices.DllImport("advapi32.dll")] private static extern bool GetTokenInformation(IntPtr token, int cls, out int info, int length, out int returned);

    public static string ClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        Native.GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static string Title(IntPtr hwnd)
    {
        var sb = new StringBuilder(512);
        Native.GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    /// <summary>The desktop, taskbar and similar shell surfaces that window tools must never move.</summary>
    public static bool IsShellWindow(IntPtr hwnd)
    {
        var cls = ClassName(hwnd);
        return cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow"
            or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland" or "XamlExplorerHostIslandWindow";
    }

    public static bool IsCloaked(IntPtr hwnd) =>
        Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    /// <summary>Visible bounds without the invisible resize borders Windows 10/11 add around windows.</summary>
    public static Native.RECT VisibleBounds(IntPtr hwnd)
    {
        if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out Native.RECT r, System.Runtime.InteropServices.Marshal.SizeOf<Native.RECT>()) == 0)
            return r;
        Native.GetWindowRect(hwnd, out r);
        return r;
    }

    /// <summary>Moves a window so its *visible* bounds land on the given rectangle (physical pixels).</summary>
    public static void PlaceVisible(IntPtr hwnd, int x, int y, int width, int height, bool async = false)
    {
        Native.GetWindowRect(hwnd, out var outer);
        var visible = VisibleBounds(hwnd);
        int l = visible.Left - outer.Left, t = visible.Top - outer.Top, r = outer.Right - visible.Right, b = outer.Bottom - visible.Bottom;
        uint flags = Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | (async ? Native.SWP_ASYNCWINDOWPOS : 0);
        Native.SetWindowPos(hwnd, IntPtr.Zero, x - l, y - t, width + l + r, height + t + b, flags);
    }

    public static Native.MONITORINFOEX MonitorOf(IntPtr hwnd) => Info(Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST));

    public static Native.MONITORINFOEX Info(IntPtr monitor)
    {
        var info = new Native.MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFOEX>() };
        Native.GetMonitorInfo(monitor, ref info);
        return info;
    }

    public static List<IntPtr> Monitors()
    {
        var list = new List<IntPtr>();
        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr _, ref Native.RECT _, IntPtr _) => { list.Add(m); return true; }, IntPtr.Zero);
        return list;
    }
}

/// <summary>"Apps to leave alone" shared by every mouse feature.</summary>
public sealed class MouseCommonSettings
{
    public string ExcludedApps { get; set; } = "";

    public bool IsExcluded(string? processName) =>
        processName is not null && ExcludedApps
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(x => x.Replace(".exe", "", StringComparison.OrdinalIgnoreCase).Equals(processName, StringComparison.OrdinalIgnoreCase));
}
