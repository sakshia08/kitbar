// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using Kitbar.App.Interop;

namespace Kitbar.App.Features.Monitor;

/// <summary>Minimal Performance Data Helper wrapper. Wildcard counters ("\GPU Engine(*)\...") are summed.</summary>
internal sealed class PdhQuery : IDisposable
{
    private readonly IntPtr _query;
    private readonly Dictionary<string, IntPtr> _counters = new();

    public PdhQuery()
    {
        var status = Native.PdhOpenQuery(null, IntPtr.Zero, out _query);
        if (status != 0) throw new InvalidOperationException($"PdhOpenQuery failed: 0x{status:X}");
    }

    public void Add(string path)
    {
        var status = Native.PdhAddEnglishCounter(_query, path, IntPtr.Zero, out var counter);
        if (status != 0) throw new InvalidOperationException($"Counter '{path}' unavailable: 0x{status:X}");
        _counters[path] = counter;
    }

    public void Collect() => Native.PdhCollectQueryData(_query);

    /// <summary>Sum of all instances of the counter (0 when none or not ready yet).</summary>
    public double Sum(string path, Func<string, bool>? instanceFilter = null)
    {
        if (!_counters.TryGetValue(path, out var counter)) return 0;
        uint size = 0;
        var status = Native.PdhGetFormattedCounterArray(counter, Native.PDH_FMT_DOUBLE, ref size, out _, IntPtr.Zero);
        if (status != Native.PDH_MORE_DATA || size == 0) return 0;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            status = Native.PdhGetFormattedCounterArray(counter, Native.PDH_FMT_DOUBLE, ref size, out var count, buffer);
            if (status != 0) return 0;
            // PDH_FMT_COUNTERVALUE_ITEM_W on 64-bit: name pointer (8), CStatus (4) + padding (4), double (8)
            const int itemSize = 24;
            double sum = 0;
            for (int i = 0; i < count; i++)
            {
                var item = buffer + i * itemSize;
                if (Marshal.ReadInt32(item, 8) != 0) continue; // instance not valid this round
                if (instanceFilter is not null && !instanceFilter(Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "")) continue;
                sum += BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16));
            }
            return sum;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public void Dispose() => Native.PdhCloseQuery(_query);
}
