// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Text.RegularExpressions;

namespace Kitbar.Core.Cleanup;

/// <summary>Parsing helpers for the values found under ...\CurrentVersion\Uninstall\&lt;key&gt;.</summary>
public static partial class UninstallCommand
{
    [GeneratedRegex(@"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}")]
    private static partial Regex Guid();

    [GeneratedRegex(@"^\s*""?([^""]*\\)?msiexec(\.exe)?""?(\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Msiexec();

    /// <summary>
    /// Splits a command line into program and arguments. Handles quoted programs and the common
    /// unquoted "C:\Program Files\App\uninst.exe /S" form (split right after ".exe").
    /// </summary>
    public static (string File, string Arguments) Split(string? command)
    {
        var c = (command ?? "").Trim();
        if (c.Length == 0) return ("", "");
        if (c[0] == '"')
        {
            int end = c.IndexOf('"', 1);
            if (end < 0) return (c.Trim('"'), "");
            return (c[1..end], c[(end + 1)..].Trim());
        }
        int exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        while (exe >= 0)
        {
            int after = exe + 4;
            if (after == c.Length) return (c, "");
            if (char.IsWhiteSpace(c[after])) return (c[..after], c[after..].Trim());
            exe = c.IndexOf(".exe", after, StringComparison.OrdinalIgnoreCase);
        }
        int space = c.IndexOf(' ');
        return space < 0 ? (c, "") : (c[..space], c[(space + 1)..].Trim());
    }

    /// <summary>The MSI product code ("{GUID}") when the entry is uninstalled through msiexec, else null.</summary>
    public static string? MsiProductCode(string? uninstallString, string? keyName, bool windowsInstaller)
    {
        if (uninstallString is not null && Msiexec().IsMatch(uninstallString))
        {
            var m = Guid().Match(uninstallString);
            if (m.Success) return m.Value.ToUpperInvariant();
        }
        if (windowsInstaller && keyName is not null)
        {
            var m = Guid().Match(keyName);
            if (m.Success && m.Value.Length == keyName.Trim().Length) return m.Value.ToUpperInvariant();
        }
        return null;
    }

    /// <summary>msiexec arguments: always /x (remove), never /i (which can repair or reinstall).</summary>
    public static string MsiArguments(string productCode, bool quiet) =>
        $"/x {productCode}" + (quiet ? " /passive /norestart" : "");

    /// <summary>InstallDate is usually "yyyyMMdd"; a few installers write other formats.</summary>
    public static DateTime? ParseInstallDate(string? value)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v)) return null;
        string[] formats = ["yyyyMMdd", "yyyy-MM-dd", "M/d/yyyy", "MM/dd/yyyy", "d.M.yyyy", "dd.MM.yyyy"];
        if (DateTime.TryParseExact(v, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d.Year is > 1990 and < 2200)
            return d;
        return null;
    }

    /// <summary>DisplayIcon is "path" or "path,index", optionally quoted.</summary>
    public static (string Path, int Index)? ParseIconLocation(string? value)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v)) return null;
        int index = 0;
        int comma = v.LastIndexOf(',');
        if (comma > 0 && int.TryParse(v[(comma + 1)..].Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i))
        {
            index = i;
            v = v[..comma].Trim();
        }
        v = v.Trim('"').Trim();
        return v.Length == 0 ? null : (Environment.ExpandEnvironmentVariables(v), index);
    }

    /// <summary>Entries that aren't apps a person installed: hidden components, updates and hotfixes.</summary>
    public static bool IsHidden(string? displayName, int systemComponent, string? parentKeyName, string? releaseType)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return true;
        if (systemComponent == 1) return true;
        if (!string.IsNullOrWhiteSpace(parentKeyName)) return true;
        if (!string.IsNullOrWhiteSpace(releaseType)) return true;
        return false;
    }
}
