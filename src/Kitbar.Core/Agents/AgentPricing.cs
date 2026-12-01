// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.RegularExpressions;

namespace Kitbar.Core.Agents;

/// <summary>US$ per million tokens.</summary>
/// <param name="CacheWrite">5-minute cache write.</param>
/// <param name="CacheWrite1h">1-hour cache write.</param>
/// <param name="LongPromptThreshold">Prompts above this many tokens use the long-prompt rate card (0 = none).</param>
public sealed record ModelPrice(
    double Input, double Output, double CacheWrite, double CacheRead, double CacheWrite1h,
    long LongPromptThreshold = 0, double LongPromptMultiplier = 1);

/// <summary>
/// API-equivalent prices, used to show what local agent usage would have cost at list price.
/// Plans (Pro/Max, ChatGPT) are flat-rate, so this is a "value" figure, not a bill.
/// </summary>
public static partial class AgentPricing
{
    private static ModelPrice Claude(double input, double output, double cacheReadMultiplier, long longPrompt = 0, double longMultiplier = 1) =>
        new(input, output, input * 1.25, input * cacheReadMultiplier, input * 2, longPrompt, longMultiplier);

    // Anthropic first-party API list prices per MTok (claude-api skill pricing table, cached 2026-11-03).
    // Cache writes are 1.25x input (5-minute TTL) and 2x (1-hour TTL); cache reads are 0.025x on Fable/Mythos 5.1+,
    // 0.05x on Opus 5.5 and Sonnet 5.5, and 0.1x elsewhere (Fable/Mythos 5: $1).
    private static readonly Dictionary<string, ModelPrice> ClaudePrices = new()
    {
        ["claude-fable-5-2"] = Claude(8, 40, 0.025),
        ["claude-mythos-5-2"] = Claude(8, 40, 0.025),
        ["claude-fable-5-1"] = Claude(10, 50, 0.025),
        ["claude-mythos-5-1"] = Claude(10, 50, 0.025),
        ["claude-fable-5"] = Claude(10, 50, 0.1),
        ["claude-mythos-5"] = Claude(10, 50, 0.1),
        ["claude-opus-5-5"] = Claude(4, 20, 0.05),
        ["claude-opus-5"] = Claude(5, 25, 0.1),
        ["claude-opus-4-8"] = Claude(5, 25, 0.1),
        ["claude-opus-4-7"] = Claude(5, 25, 0.1),
        ["claude-opus-4-6"] = Claude(5, 25, 0.1),
        ["claude-sonnet-5-5"] = Claude(2, 10, 0.05),
        ["claude-sonnet-5"] = Claude(2, 10, 0.1),
        ["claude-sonnet-4-6"] = Claude(3, 15, 0.1),
        // Haiku 5.5 has two rate cards: $0.10/$0.50 up to 100K prompt tokens, $0.50/$2.50 above.
        ["claude-haiku-5-5"] = Claude(0.10, 0.50, 0.1, 100_000, 5),
        ["claude-haiku-4-5"] = Claude(1, 5, 0.1),
        // Older models still seen in logs (legacy list prices; not in the current price table, verify if it matters).
        ["claude-opus-4-5"] = Claude(5, 25, 0.1),
        ["claude-sonnet-4-5"] = Claude(3, 15, 0.1),
        ["claude-sonnet-4"] = Claude(3, 15, 0.1),
        ["claude-opus-4-1"] = Claude(15, 75, 0.1),
        ["claude-opus-4"] = Claude(15, 75, 0.1),
    };

    // OpenAI models used by Codex: approximate, update as needed. CacheRead is the cached-input price.
    private static readonly Dictionary<string, ModelPrice> OpenAiPrices = new()
    {
        ["gpt-5"] = new(1.25, 10, 0, 0.125, 0),
        ["gpt-5-codex"] = new(1.25, 10, 0, 0.125, 0),
        ["gpt-5.1"] = new(1.25, 10, 0, 0.125, 0),
        ["gpt-5.1-codex"] = new(1.25, 10, 0, 0.125, 0),
        ["gpt-5.1-codex-max"] = new(1.25, 10, 0, 0.125, 0),
        ["gpt-5-mini"] = new(0.25, 2, 0, 0.025, 0),
        ["gpt-5.1-codex-mini"] = new(0.25, 2, 0, 0.025, 0),
        ["gpt-5-nano"] = new(0.05, 0.40, 0, 0.005, 0),
        ["gpt-4.1"] = new(2, 8, 0, 0.50, 0),
        ["o3"] = new(2, 8, 0, 0.50, 0),
        ["o4-mini"] = new(1.10, 4.40, 0, 0.275, 0),
        ["codex-mini-latest"] = new(1.50, 6, 0, 0.375, 0),
    };

    /// <summary>Fast mode bills at twice the standard rate on every model that offers it.</summary>
    public const double FastMultiplier = 2;

    [GeneratedRegex(@"(-\d{8}|@\d{8}|\[[^\]]*\])$")]
    private static partial Regex Suffix();

    /// <summary>"anthropic.claude-opus-4-5-20251101[1m]" → "claude-opus-4-5".</summary>
    public static string Normalize(string model)
    {
        var m = model.Trim().ToLowerInvariant();
        foreach (var prefix in new[] { "anthropic.", "us.anthropic.", "eu.anthropic.", "apac.anthropic.", "global.anthropic.", "openai/", "anthropic/" })
            if (m.StartsWith(prefix, StringComparison.Ordinal)) m = m[prefix.Length..];
        for (int i = 0; i < 3; i++)
        {
            var stripped = Suffix().Replace(m, "");
            if (stripped == m) break;
            m = stripped;
        }
        if (m.EndsWith("-v1:0", StringComparison.Ordinal)) m = m[..^5];
        return m;
    }

    /// <summary>The price for a model id, matching the longest known name followed by end or '-'; null when unknown.</summary>
    public static ModelPrice? Find(string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return null;
        var m = Normalize(model);
        var table = m.StartsWith("claude", StringComparison.Ordinal) ? ClaudePrices : OpenAiPrices;
        if (table.TryGetValue(m, out var exact)) return exact;
        string? best = null;
        foreach (var key in table.Keys)
            if (m.Length > key.Length && m.StartsWith(key, StringComparison.Ordinal) && m[key.Length] == '-' && (best is null || key.Length > best.Length))
                best = key;
        return best is null ? null : table[best];
    }

    /// <summary>
    /// Cost in US$. <paramref name="cacheWrite1h"/> is the part of <see cref="TokenCounts.CacheWrite"/> written with the
    /// 1-hour TTL. Returns null for unknown models.
    /// </summary>
    public static double? Cost(string? model, TokenCounts t, long cacheWrite1h = 0, bool fast = false)
    {
        if (Find(model) is not { } p) return null;
        long write1h = Math.Clamp(cacheWrite1h, 0, t.CacheWrite);
        long write5m = t.CacheWrite - write1h;
        double usd = (t.Input * p.Input + t.Output * p.Output + write5m * p.CacheWrite + write1h * p.CacheWrite1h + t.CacheRead * p.CacheRead) / 1_000_000.0;
        if (p.LongPromptThreshold > 0 && t.Input + t.CacheWrite + t.CacheRead > p.LongPromptThreshold) usd *= p.LongPromptMultiplier;
        if (fast) usd *= FastMultiplier;
        return usd;
    }

    /// <summary>"claude-opus-5-5-20260101" → "opus 5.5", "gpt-5-codex" → "gpt-5-codex".</summary>
    public static string DisplayName(string model)
    {
        var m = Normalize(model);
        if (!m.StartsWith("claude-", StringComparison.Ordinal)) return m;
        var parts = m["claude-".Length..].Split('-');
        if (parts.Length == 0) return m;
        var version = string.Join('.', parts.Skip(1).TakeWhile(p => p.Length <= 2 && p.All(char.IsDigit)));
        return version.Length == 0 ? parts[0] : $"{parts[0]} {version}";
    }
}
