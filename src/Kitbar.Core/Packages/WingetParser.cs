// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kitbar.Core.Packages;

/// <summary>
/// Reads winget's console tables:
/// <code>
/// Name               Id            Version Available Source
/// ---------------------------------------------------------
/// VLC media player   VideoLAN.VLC  3.0.23  3.0.24    winget
/// 1 upgrades available.
/// </code>
/// Column starts come from the header (measured in terminal cells, so CJK names that take two cells per
/// character line up). Spinner / progress-bar junk, ANSI escapes, footers and several tables in one output
/// are tolerated. Later tables (e.g. "…require explicit targeting for upgrade:") are marked
/// <see cref="WingetPackage.ExplicitOnly"/>.
/// </summary>
public static partial class WingetParser
{
    public const char Ellipsis = '…';

    private sealed record Column(string Header, int Start);

    // ---------------------------------------------------------------- cleaning

    /// <summary>
    /// Splits output into the lines a terminal would end up showing: ANSI escapes removed, backspaces applied,
    /// and for "\r"-overwritten lines (spinners, progress bars) only the last non-blank segment kept.
    /// </summary>
    public static List<string> CleanLines(string output)
    {
        var result = new List<string>();
        foreach (var raw in output.Replace("\r\n", "\n").Split('\n'))
        {
            var line = AnsiRx().Replace(raw, "");
            if (line.Contains('\b')) line = ApplyBackspaces(line);
            if (line.Contains('\r'))
            {
                var segments = line.Split('\r');
                line = segments.LastOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "";
            }
            result.Add(line.TrimEnd());
        }
        return result;
    }

    private static string ApplyBackspaces(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c == '\b') { if (sb.Length > 0) sb.Length--; }
            else sb.Append(c);
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"\x1B(?:\[[0-9;?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])")]
    private static partial Regex AnsiRx();

    // ---------------------------------------------------------------- tables

    public static bool IsDashLine(string line)
    {
        var t = line.Trim();
        return t.Length >= 3 && t.All(c => c == '-');
    }

    /// <summary>Parses every table in <paramref name="output"/> (list, upgrade or search output).</summary>
    public static List<WingetPackage> ParseTable(string output) => ParseTable(CleanLines(output));

    public static List<WingetPackage> ParseTable(IReadOnlyList<string> lines)
    {
        var packages = new List<WingetPackage>();
        int table = 0;
        for (int i = 1; i < lines.Count; i++)
        {
            if (!IsDashLine(lines[i]) || string.IsNullOrWhiteSpace(lines[i - 1])) continue;
            var columns = Columns(lines[i - 1]);
            if (columns.Count < 2) continue;

            // Rows run until the next table's header (a line followed by dashes).
            int end = i + 1;
            while (end < lines.Count && !(end + 1 < lines.Count && IsDashLine(lines[end + 1]) && !string.IsNullOrWhiteSpace(lines[end]))) end++;

            var rows = new List<string[]>();
            for (int j = i + 1; j < end; j++)
                if (SplitRow(lines[j], columns) is { } cells) rows.Add(cells);

            var map = MapColumns(columns, rows);
            foreach (var cells in rows)
            {
                string Cell(int idx) => idx >= 0 && idx < cells.Length ? cells[idx] : "";
                string name = Cell(map.Name), id = Cell(map.Id), version = Cell(map.Version);
                if (name.Length == 0 || id.Length == 0) continue;
                var available = Cell(map.Available);
                var source = Cell(map.Source);
                packages.Add(new WingetPackage(name, id, version, available.Length == 0 ? null : available, source.Length == 0 ? null : source)
                {
                    ExplicitOnly = table > 0,
                });
            }
            table++;
            i = end - 1;
        }
        return packages;
    }

    /// <summary>Header words and the terminal cell each starts at.</summary>
    private static List<Column> Columns(string header)
    {
        var cols = new List<Column>();
        int cell = 0;
        bool prevSpace = true;
        var word = new StringBuilder();
        int wordStart = 0;
        foreach (var r in header.EnumerateRunes())
        {
            bool space = Rune.IsWhiteSpace(r);
            if (!space && prevSpace) { wordStart = cell; word.Clear(); }
            if (!space) word.Append(r.ToString());
            if (space && !prevSpace) cols.Add(new Column(word.ToString(), wordStart));
            prevSpace = space;
            cell += DisplayWidth.Of(r);
        }
        if (!prevSpace) cols.Add(new Column(word.ToString(), wordStart));
        return cols;
    }

    /// <summary>Cuts a row at the header's column starts; null when the line isn't a table row (footer, junk).</summary>
    private static string[]? SplitRow(string line, List<Column> columns)
    {
        if (string.IsNullOrWhiteSpace(line) || IsDashLine(line)) return null;
        var trimmed = line.TrimEnd();
        // Sentences ("3 upgrades available.", "…require explicit targeting for upgrade:") rather than padded cells.
        if ((trimmed.EndsWith('.') || trimmed.EndsWith(':')) && !trimmed.Contains("  ")) return null;

        var cells = new StringBuilder[columns.Count];
        for (int k = 0; k < cells.Length; k++) cells[k] = new StringBuilder();
        int cell = 0, col = 0;
        bool lastBlank = true;
        foreach (var r in line.EnumerateRunes())
        {
            if (col + 1 < columns.Count && cell >= columns[col + 1].Start)
            {
                // winget always leaves a blank cell before a column; text running across (or a wide character
                // straddling the boundary) means this line isn't a row.
                if (!lastBlank) return null;
                while (col + 1 < columns.Count && cell >= columns[col + 1].Start) col++;
            }
            cells[col].Append(r.ToString());
            cell += DisplayWidth.Of(r);
            lastBlank = Rune.IsWhiteSpace(r);
        }
        return cells.Select(c => c.ToString().Trim()).ToArray();
    }

    private sealed record ColumnMap(int Name, int Id, int Version, int Available, int Source);

    private static ColumnMap MapColumns(List<Column> columns, List<string[]> rows)
    {
        int Find(string header) => columns.FindIndex(c => c.Header.Equals(header, StringComparison.OrdinalIgnoreCase));
        int n = columns.Count;
        int name = Find("Name"), id = Find("Id"), version = Find("Version");
        if (name < 0) name = 0;
        if (id < 0) id = 1;
        if (version < 0) version = n > 2 ? 2 : -1;
        int available = Find("Available"), source = Find("Source");
        if (available >= 0 || source >= 0 || Find("Match") >= 0 || n < 4)
            return new ColumnMap(name, id, version, available, source); // "Match" is ignored

        // Localized headers ("Verfügbar", "ソース"…): winget's column order is fixed, so go by position.
        bool LooksLikeSource(int k) =>
            rows.Any(r => r[k].Length > 0) && rows.All(r => r[k].Length == 0 || (!r[k].Any(char.IsDigit) && !r[k].Contains(' ')));
        if (LooksLikeSource(n - 1)) source = n - 1;
        int extra = source == 3 ? -1 : 3;
        // Search's "Match" column ("Tag: vlc", "Moniker: vlc") isn't a version.
        if (extra >= 0 && rows.Any(r => r[extra].Contains(": "))) extra = -1;
        return new ColumnMap(name, id, version, extra, source);
    }

    // ---------------------------------------------------------------- truncation

    /// <summary>Replaces Ids winget shortened with "…" by the single full Id that starts the same way.</summary>
    public static List<WingetPackage> ResolveTruncatedIds(IEnumerable<WingetPackage> packages, IEnumerable<string> fullIds)
    {
        var ids = fullIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return packages.Select(p =>
        {
            if (!p.IdTruncated) return p;
            var prefix = p.Id[..^1];
            var hits = ids.Where(i => i.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
            return hits.Count == 1 ? p with { Id = hits[0] } : p;
        }).ToList();
    }

    /// <summary>Reads the JSON written by <c>winget export -o file --include-versions</c>.</summary>
    public static List<WingetExportEntry> ParseExport(string json)
    {
        var result = new List<WingetExportEntry>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("Sources", out var sources) || sources.ValueKind != JsonValueKind.Array) return result;
            foreach (var src in sources.EnumerateArray())
            {
                string? sourceName = src.TryGetProperty("SourceDetails", out var d) && d.TryGetProperty("Name", out var n) ? n.GetString() : null;
                if (!src.TryGetProperty("Packages", out var pkgs) || pkgs.ValueKind != JsonValueKind.Array) continue;
                foreach (var p in pkgs.EnumerateArray())
                {
                    if (!p.TryGetProperty("PackageIdentifier", out var id) || id.GetString() is not { Length: > 0 } ids) continue;
                    string? version = p.TryGetProperty("Version", out var v) ? v.GetString() : null;
                    result.Add(new WingetExportEntry(ids, version, sourceName));
                }
            }
        }
        catch (JsonException) { }
        return result;
    }

    // ---------------------------------------------------------------- errors

    public const int NoPackagesFound = unchecked((int)0x8A150014);
    public const int UpdateNotApplicable = unchecked((int)0x8A15002B);
    public const int RebootRequiredToFinish = unchecked((int)0x8A150109);

    private static readonly Dictionary<uint, string> KnownCodes = new()
    {
        [0x8A150005] = "Cancelled",
        [0x8A150008] = "Download failed",
        [0x8A150010] = "No installer fits this PC",
        [0x8A150011] = "The installer's hash doesn't match the manifest",
        [0x8A150014] = "No package found",
        [0x8A150016] = "Several packages match; be more specific",
        [0x8A15002B] = "No applicable update found",
        [0x8A150101] = "The app is in use; close it and try again",
        [0x8A150102] = "Another installation is in progress",
        [0x8A150103] = "A file is in use; close the app and try again",
        [0x8A150104] = "A dependency is missing",
        [0x8A150105] = "The disk is full",
        [0x8A150106] = "Not enough memory",
        [0x8A150107] = "No network connection",
        [0x8A150108] = "The installer failed; contact the app's support",
        [0x8A150109] = "Restart Windows to finish",
        [0x8A15010A] = "Restart Windows, then try again",
        [0x8A15010B] = "The installer restarted Windows",
        [0x8A15010C] = "Cancelled in the installer",
        [0x8A15010D] = "Already installed",
        [0x8A15010E] = "A newer version is already installed",
        [0x8A15010F] = "Blocked by policy",
    };

    /// <summary>A short description of a winget exit code, or null when unknown.</summary>
    public static string? Describe(int exitCode) => KnownCodes.GetValueOrDefault(unchecked((uint)exitCode));

    /// <summary>The most useful single line to show for a failed run.</summary>
    public static string ErrorLine(IEnumerable<string> lines, int exitCode)
    {
        var useful = lines.Select(l => l.Trim()).Where(l => l.Length > 0 && l.Any(char.IsLetter) && !IsDashLine(l)).ToList();
        string[] keys = ["fail", "error", "cancel", "denied", "unable", "cannot", "can't", "not ", "no applicable", "blocked", "in use"];
        var hit = useful.LastOrDefault(l => keys.Any(k => l.Contains(k, StringComparison.OrdinalIgnoreCase)));
        var described = Describe(exitCode);
        if (hit is not null) return hit;
        if (described is not null) return described;
        return useful.LastOrDefault() is { } last ? last : $"winget exited with code 0x{unchecked((uint)exitCode):X8}";
    }
}
