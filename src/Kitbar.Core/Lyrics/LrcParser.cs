// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Text.RegularExpressions;

namespace Kitbar.Core.Lyrics;

public sealed record LyricLine(TimeSpan At, string Text);

/// <summary>Parses time-synced lyrics in the common LRC format ("[mm:ss.xx]text").</summary>
public static partial class LrcParser
{
    [GeneratedRegex(@"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]")]
    private static partial Regex Stamp();

    public static IReadOnlyList<LyricLine> Parse(string lrc)
    {
        var lines = new List<LyricLine>();
        foreach (var raw in lrc.Split('\n'))
        {
            var line = raw.Trim();
            var matches = Stamp().Matches(line);
            if (matches.Count == 0 || matches[0].Index != 0) continue;
            int textStart = 0;
            var stamps = new List<TimeSpan>();
            foreach (Match m in matches)
            {
                if (m.Index != textStart) break; // stamps must be consecutive at the start
                textStart = m.Index + m.Length;
                int min = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                int sec = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                double frac = 0;
                if (m.Groups[3].Success)
                {
                    var f = m.Groups[3].Value;
                    frac = int.Parse(f, CultureInfo.InvariantCulture) / Math.Pow(10, f.Length);
                }
                stamps.Add(TimeSpan.FromSeconds(min * 60 + sec + frac));
            }
            var text = line[textStart..].Trim();
            foreach (var at in stamps) lines.Add(new LyricLine(at, text));
        }
        return lines.OrderBy(l => l.At).ToList();
    }

    /// <summary>Index of the line being sung at <paramref name="position"/>, or -1 before the first line.</summary>
    public static int IndexAt(IReadOnlyList<LyricLine> lines, TimeSpan position)
    {
        int lo = 0, hi = lines.Count - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (lines[mid].At <= position) { found = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return found;
    }
}
