// SPDX-License-Identifier: GPL-3.0-or-later
namespace Kitbar.Core.Commands;

/// <summary>Subsequence fuzzy matcher for launcher-style search. Higher scores are better; 0 means no match.</summary>
public static class FuzzyMatcher
{
    private const int CharMatch = 10;
    private const int WordStartBonus = 15;
    private const int FirstCharBonus = 10;
    private const int ConsecutiveBonus = 10;
    private const int GapPenalty = 1;
    private const int MaxLeadingPenalty = 10;
    private const int PrefixBonus = 50;
    private const int ExactBonus = 100;

    public static int Score(string query, string candidate)
    {
        if (string.IsNullOrEmpty(query)) return 1;
        if (string.IsNullOrEmpty(candidate) || query.Length > candidate.Length) return 0;

        int n = query.Length, m = candidate.Length;
        var q = query.ToLowerInvariant();
        var c = candidate.ToLowerInvariant();

        // Cheap reject: query must be a subsequence.
        for (int i = 0, j = 0; i < n; j++)
        {
            if (j >= m) return 0;
            if (q[i] == c[j]) i++;
        }

        var charBonus = new int[m];
        for (int j = 0; j < m; j++)
        {
            charBonus[j] = CharMatch;
            if (IsWordStart(candidate, j)) charBonus[j] += WordStartBonus;
            if (j == 0) charBonus[j] += FirstCharBonus;
        }

        // best[j] = best score with the current query char matched at candidate position j (int.MinValue = impossible).
        var best = new int[m];
        var next = new int[m];
        for (int j = 0; j < m; j++)
            best[j] = q[0] == c[j] ? charBonus[j] - Math.Min(j, MaxLeadingPenalty) * GapPenalty : int.MinValue;

        for (int i = 1; i < n; i++)
        {
            for (int j = 0; j < m; j++)
            {
                next[j] = int.MinValue;
                if (q[i] != c[j]) continue;
                for (int k = i - 1; k < j; k++)
                {
                    if (best[k] == int.MinValue) continue;
                    int gap = j - k - 1;
                    int s = best[k] + charBonus[j] + (gap == 0 ? ConsecutiveBonus : -gap * GapPenalty);
                    if (s > next[j]) next[j] = s;
                }
            }
            (best, next) = (next, best);
        }

        int total = int.MinValue;
        foreach (var s in best) if (s > total) total = s;
        if (total == int.MinValue) return 0;

        if (c.StartsWith(q, StringComparison.Ordinal)) total += PrefixBonus;
        if (c == q) total += ExactBonus;
        total -= (m - n) / 2;
        return Math.Max(1, total);
    }

    private static bool IsWordStart(string s, int i)
    {
        if (i == 0) return true;
        char prev = s[i - 1], cur = s[i];
        if (prev is ' ' or '-' or '_' or '.' or '/' or '\\') return char.IsLetterOrDigit(cur);
        if (char.IsLower(prev) && char.IsUpper(cur)) return true;
        if (char.IsLetter(prev) && char.IsDigit(cur)) return true;
        return false;
    }
}
