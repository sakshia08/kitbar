// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using Kitbar.App.Interop;
using Kitbar.Core.Net;

namespace Kitbar.App.Features.Tools;

/// <summary>Reads listening TCP ports and bound UDP ports with their owning process ids.</summary>
public static class PortTable
{
    public static List<ListeningPort> Read()
    {
        var all = new List<ListeningPort>();
        all.AddRange(PortTableParser.ParseTcp4(Fetch(true, Native.AF_INET)));
        all.AddRange(PortTableParser.ParseTcp6(Fetch(true, Native.AF_INET6)));
        all.AddRange(PortTableParser.ParseUdp4(Fetch(false, Native.AF_INET)));
        all.AddRange(PortTableParser.ParseUdp6(Fetch(false, Native.AF_INET6)));
        return all.DistinctBy(p => (p.Protocol, p.Address, p.Port, p.Pid)).OrderBy(p => p.Port).ToList();
    }

    private static byte[] Fetch(bool tcp, int family)
    {
        int size = 0;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            Call(tcp, IntPtr.Zero, ref size, family);
            if (size == 0) return [];
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                var result = Call(tcp, buffer, ref size, family);
                if (result == 0)
                {
                    var bytes = new byte[size];
                    Marshal.Copy(buffer, bytes, 0, size);
                    return bytes;
                }
                if (result != 122) return []; // 122 = buffer too small (table grew); retry
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return [];
    }

    private static uint Call(bool tcp, IntPtr buffer, ref int size, int family) => tcp
        ? Native.GetExtendedTcpTable(buffer, ref size, true, family, Native.TCP_TABLE_OWNER_PID_LISTENER, 0)
        : Native.GetExtendedUdpTable(buffer, ref size, true, family, Native.UDP_TABLE_OWNER_PID, 0);
}
