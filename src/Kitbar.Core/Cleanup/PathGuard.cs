// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.RegularExpressions;

namespace Kitbar.Core.Cleanup;

/// <summary>String-level path checks. Pure: never touches the disk, so it can be unit tested.</summary>
public static partial class PathRules
{
    [GeneratedRegex(@"~\d")]
    private static partial Regex ShortName();

    /// <summary>True when any segment looks like an 8.3 short name ("PROGRA~2", "DOCUME~1"), which could alias a protected folder.</summary>
    public static bool HasShortNameSegment(string? path) =>
        path is not null && path.Split('\\', '/').Any(s => ShortName().IsMatch(s));

    private static readonly char[] Wildcards = ['*', '?', '"', '<', '>', '|'];

    /// <summary>
    /// "c:/A/b/" → "C:\A\b". Returns null for anything that isn't a plain absolute local-drive path:
    /// relative paths, UNC/device paths (\\server, \\?\), "." or ".." segments, wildcards, alternate data streams.
    /// </summary>
    public static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var p = path.Trim().Replace('/', '\\');
        if (p.Length < 3 || !char.IsAsciiLetter(p[0]) || p[1] != ':' || p[2] != '\\') return null;
        if (p.IndexOfAny(Wildcards) >= 0 || p.IndexOf(':', 2) >= 0) return null;
        var parts = p[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            // ".", "..", or a name ending in dots/spaces that Windows would silently trim to another name
            if (part.TrimEnd(' ', '.').Length != part.Length) return null;
        }
        return char.ToUpperInvariant(p[0]) + @":\" + string.Join('\\', parts);
    }

    /// <summary>Number of folders below the drive root ("C:\" = 0, "C:\a\b" = 2). -1 when invalid.</summary>
    public static int Depth(string? path)
    {
        var n = Normalize(path);
        if (n is null) return -1;
        return n.Length <= 3 ? 0 : n[3..].Split('\\').Length;
    }

    /// <summary>True when both are valid and <paramref name="path"/> is <paramref name="root"/> or below it.</summary>
    public static bool IsSameOrInside(string? path, string? root)
    {
        var p = Normalize(path); var r = Normalize(root);
        if (p is null || r is null) return false;
        if (p.Equals(r, StringComparison.OrdinalIgnoreCase)) return true;
        var prefix = r.EndsWith('\\') ? r : r + "\\";
        return p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True when <paramref name="path"/> is below <paramref name="root"/> (not the root itself).</summary>
    public static bool IsStrictlyInside(string? path, string? root) =>
        IsSameOrInside(path, root) && !string.Equals(Normalize(path), Normalize(root), StringComparison.OrdinalIgnoreCase);

    public static bool SamePath(string? a, string? b)
    {
        var x = Normalize(a); var y = Normalize(b);
        return x is not null && y is not null && x.Equals(y, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// The last check before anything is removed. A path passes only when it is strictly inside one of the
/// allowed roots, deep enough, not inside (or a parent of) a protected folder, and not one of the
/// structural folders that must never go (AppData, Program Files, the profile…).
/// </summary>
public sealed class DeletionGuard
{
    private readonly List<string> _allowed;
    private readonly List<string> _neverInside;
    private readonly List<string> _neverRemove;
    private readonly Func<string, string?>? _expand;

    /// <param name="allowedRoots">Targets must be strictly inside one of these.</param>
    /// <param name="neverInside">Never touch anything in these folders, nor any folder that contains them (Documents, Desktop, Windows…).</param>
    /// <param name="neverRemove">Never remove these folders or any folder that contains them, but their contents may go (AppData, Program Files…).</param>
    /// <param name="minDepth">Minimum folders below the drive root ("C:\a\b" = 2).</param>
    /// <param name="expand">
    /// Turns a path into its full long form (8.3 short names expanded) — applied to the roots, the protected
    /// folders and every candidate before comparing. Paths still holding a short-name segment afterwards are refused.
    /// </param>
    public DeletionGuard(IEnumerable<string?> allowedRoots, IEnumerable<string?> neverInside, IEnumerable<string?> neverRemove,
        int minDepth = 2, Func<string, string?>? expand = null)
    {
        _expand = expand;
        _allowed = Clean(allowedRoots);
        _neverInside = Clean(neverInside);
        _neverRemove = Clean(neverRemove);
        MinDepth = Math.Max(1, minDepth);
    }

    public int MinDepth { get; }
    public IReadOnlyList<string> AllowedRoots => _allowed;

    private List<string> Clean(IEnumerable<string?> paths) =>
        paths.Select(Prepare).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Expanded (if an expander was given) and normalized; null when invalid or still holding a short name.</summary>
    public string? Prepare(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string? p = path;
        if (_expand is not null)
        {
            try { p = _expand(path); }
            catch (Exception) { return null; }
        }
        var n = PathRules.Normalize(p);
        return n is null || PathRules.HasShortNameSegment(n) ? null : n;
    }

    /// <summary>The allowed root that contains the path (deepest one), or null.</summary>
    public string? MatchingRoot(string? path)
    {
        var p = Prepare(path);
        return p is null ? null : _allowed.Where(r => PathRules.IsStrictlyInside(p, r)).OrderByDescending(r => r.Length).FirstOrDefault();
    }

    public bool IsAllowed(string? path) => Check(path) is null;

    /// <summary>Null when the path may be removed, otherwise the reason it may not.</summary>
    public string? Check(string? path)
    {
        var p = Prepare(path);
        if (p is null) return "not a plain local long-form path";
        if (PathRules.Depth(p) < MinDepth) return "too close to the drive root";
        if (!_allowed.Any(r => PathRules.IsStrictlyInside(p, r))) return "outside the allowed folders";
        foreach (var n in _neverInside)
        {
            if (PathRules.IsSameOrInside(p, n)) return $"inside protected folder {n}";
            if (PathRules.IsSameOrInside(n, p)) return $"contains protected folder {n}";
        }
        foreach (var n in _neverRemove)
            if (PathRules.IsSameOrInside(n, p)) return $"is or contains {n}";
        return null;
    }
}
