// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;

namespace Kitbar.App.Services;

/// <summary>
/// A tray app spends most of its life idle: after windows close, give memory back so the PC has more for real work.
/// Pages come back on demand if they're needed again.
/// </summary>
public static class MemoryTrim
{
    private static long _last;

    public static void Soon(int delayMs = 1500)
    {
        _ = Task.Delay(delayMs).ContinueWith(_ => Now(), TaskScheduler.Default);
    }

    public static void Now()
    {
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _last) < 10_000) return;
        Interlocked.Exchange(ref _last, now);
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: true);
        SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, -1, -1);
    }

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint min, nint max);
}
