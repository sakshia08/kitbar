// SPDX-License-Identifier: GPL-3.0-or-later
using System.Net;

namespace Kitbar.Core.Net;

public sealed record ListeningPort(string Protocol, string Address, int Port, int Pid);

/// <summary>Parses the buffers returned by GetExtendedTcpTable / GetExtendedUdpTable (OWNER_PID variants).</summary>
public static class PortTableParser
{
    private const int Tcp4Row = 24, Tcp6Row = 56, Udp4Row = 12, Udp6Row = 28;

    public static List<ListeningPort> ParseTcp4(ReadOnlySpan<byte> b) =>
        Parse(b, Tcp4Row, r => new ListeningPort("TCP", V4(r, 4), Port(r, 8), Int(r, 20)));

    public static List<ListeningPort> ParseTcp6(ReadOnlySpan<byte> b) =>
        Parse(b, Tcp6Row, r => new ListeningPort("TCP", V6(r, 0), Port(r, 20), Int(r, 52)));

    public static List<ListeningPort> ParseUdp4(ReadOnlySpan<byte> b) =>
        Parse(b, Udp4Row, r => new ListeningPort("UDP", V4(r, 0), Port(r, 4), Int(r, 8)));

    public static List<ListeningPort> ParseUdp6(ReadOnlySpan<byte> b) =>
        Parse(b, Udp6Row, r => new ListeningPort("UDP", V6(r, 0), Port(r, 20), Int(r, 24)));

    private delegate ListeningPort RowReader(ReadOnlySpan<byte> row);

    private static List<ListeningPort> Parse(ReadOnlySpan<byte> b, int rowSize, RowReader read)
    {
        var list = new List<ListeningPort>();
        if (b.Length < 4) return list;
        long count = BitConverter.ToUInt32(b[..4]);
        for (long i = 0; i < count; i++)
        {
            int offset = 4 + (int)(i * rowSize);
            if (offset + rowSize > b.Length) break;
            list.Add(read(b.Slice(offset, rowSize)));
        }
        return list;
    }

    private static int Int(ReadOnlySpan<byte> r, int at) => BitConverter.ToInt32(r.Slice(at, 4));
    private static int Port(ReadOnlySpan<byte> r, int at) => (r[at] << 8) | r[at + 1];
    private static string V4(ReadOnlySpan<byte> r, int at) => new IPAddress(r.Slice(at, 4)).ToString();
    private static string V6(ReadOnlySpan<byte> r, int at) => "[" + new IPAddress(r.Slice(at, 16)).ToString() + "]";
}
