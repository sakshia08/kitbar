// SPDX-License-Identifier: GPL-3.0-or-later
using Kitbar.Core.Net;

namespace Kitbar.Tests;

public class PortTableParserTests
{
    private static byte[] Dwords(params uint[] values) => values.SelectMany(BitConverter.GetBytes).ToArray();

    // Ports are stored in network byte order in the low 16 bits.
    private static uint NetPort(int port) => (uint)(((port & 0xFF) << 8) | ((port >> 8) & 0xFF));

    [Fact]
    public void Parses_tcp4_listeners()
    {
        // 1 row: state=LISTEN(2), local 127.0.0.1:3000, remote 0, pid 4242
        var bytes = Dwords(1, 2, 0x0100007F, NetPort(3000), 0, 0, 4242);
        var rows = PortTableParser.ParseTcp4(bytes);
        var row = Assert.Single(rows);
        Assert.Equal(new ListeningPort("TCP", "127.0.0.1", 3000, 4242), row);
    }

    [Fact]
    public void Parses_udp4_rows()
    {
        var bytes = Dwords(2, 0, NetPort(53), 10, 0x0100A8C0, NetPort(5353), 11);
        var rows = PortTableParser.ParseUdp4(bytes);
        Assert.Equal(2, rows.Count);
        Assert.Equal(new ListeningPort("UDP", "0.0.0.0", 53, 10), rows[0]);
        Assert.Equal(new ListeningPort("UDP", "192.168.0.1", 5353, 11), rows[1]);
    }

    [Fact]
    public void Parses_tcp6_listeners()
    {
        var addr = new byte[16]; addr[15] = 1; // ::1
        var row = addr.Concat(Dwords(0, NetPort(8080))).Concat(new byte[16]).Concat(Dwords(0, 0, 2, 77)).ToArray();
        var bytes = Dwords(1).Concat(row).ToArray();
        var parsed = Assert.Single(PortTableParser.ParseTcp6(bytes));
        Assert.Equal(new ListeningPort("TCP", "[::1]", 8080, 77), parsed);
    }

    [Fact]
    public void Truncated_buffer_returns_what_fits()
    {
        var bytes = Dwords(3, 2, 0, NetPort(80), 0, 0, 1); // claims 3 rows, has 1
        Assert.Single(PortTableParser.ParseTcp4(bytes));
        Assert.Empty(PortTableParser.ParseTcp4([]));
    }
}
