// SPDX-License-Identifier: GPL-3.0-or-later
namespace Kitbar.Core.Startup;

/// <summary>
/// The "StartupApproved" values Task Manager uses to turn startup apps on and off without removing them:
/// 12 bytes, first byte even = enabled (2 or 6), odd = disabled (3 or 7), bytes 4–11 = when it was disabled (FILETIME).
/// </summary>
public static class StartupApproval
{
    public static bool IsEnabled(byte[]? value) => value is not { Length: > 0 } || (value[0] & 1) == 0;

    public static byte[] Enabled() => [2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    public static byte[] Disabled(DateTime utcNow)
    {
        var bytes = new byte[12];
        bytes[0] = 3;
        BitConverter.GetBytes(utcNow.ToFileTimeUtc()).CopyTo(bytes, 4);
        return bytes;
    }

    /// <summary>The executable part of a Run command line ("\"C:\a b\x.exe\" -y" → "C:\a b\x.exe").</summary>
    /// <param name="exists">Used to find unquoted paths with spaces ("C:\Program Files\x.exe /y").</param>
    public static string ProgramPath(string command, Func<string, bool> exists)
    {
        var c = command.Trim();
        if (c.Length == 0) return "";
        if (c[0] == '"')
        {
            int end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : c.Trim('"');
        }
        // Unquoted: try longer and longer prefixes ending in .exe that exist.
        int search = 0;
        while (true)
        {
            int exe = c.IndexOf(".exe", search, StringComparison.OrdinalIgnoreCase);
            if (exe < 0) break;
            var candidate = c[..(exe + 4)];
            if (exists(candidate)) return candidate;
            search = exe + 4;
        }
        int space = c.IndexOf(' ');
        var first = space < 0 ? c : c[..space];
        return first.TrimEnd(',');
    }
}
