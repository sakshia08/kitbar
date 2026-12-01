// SPDX-License-Identifier: GPL-3.0-or-later
namespace Kitbar.Core.Agents;

public enum AgentKind { ClaudeCode, Codex }

public static class AgentNames
{
    public static string Name(AgentKind a) => a == AgentKind.ClaudeCode ? "Claude Code" : "Codex";
    public static string Short(AgentKind a) => a == AgentKind.ClaudeCode ? "Claude" : "Codex";
}

/// <summary>Token counts. <see cref="Input"/> is uncached input; cache reads/writes are counted separately.</summary>
public readonly record struct TokenCounts(long Input, long Output, long CacheWrite, long CacheRead)
{
    public static readonly TokenCounts Zero = default;

    /// <summary>Everything the model processed, cache reads included (what ccusage calls total tokens).</summary>
    public long Total => Input + Output + CacheWrite + CacheRead;

    public bool IsZero => Input == 0 && Output == 0 && CacheWrite == 0 && CacheRead == 0;

    public static TokenCounts operator +(TokenCounts a, TokenCounts b) =>
        new(a.Input + b.Input, a.Output + b.Output, a.CacheWrite + b.CacheWrite, a.CacheRead + b.CacheRead);
}

/// <summary>One billed model call, already priced. <see cref="Cost"/> is null when the model has no known price.</summary>
public sealed record UsageEvent(AgentKind Agent, DateTimeOffset Timestamp, string Model, TokenCounts Tokens, double? Cost, string Session);

/// <summary>A plan limit window as reported by the agent itself (Codex writes these into its logs).</summary>
/// <param name="UsedPercent">0..100.</param>
/// <param name="WindowMinutes">300 for the 5-hour window, 10080 for the weekly one; 0 when unknown.</param>
public sealed record RateLimitInfo(double UsedPercent, int WindowMinutes, DateTimeOffset? ResetsAt);

/// <summary>A Claude-style 5-hour usage block.</summary>
public sealed record UsageBlock(DateTimeOffset Start, DateTimeOffset End, DateTimeOffset LastEvent, TokenCounts Tokens, double Cost, bool HasUnpriced)
{
    public bool IsActive(DateTimeOffset now) => now >= Start && now < End;
}

public sealed record DayUsage(DateOnly Date, TokenCounts Tokens, double Cost);

public sealed record ModelUsage(string Model, TokenCounts Tokens, double Cost, bool Priced);

/// <summary>A session (one log file, or a session plus its sub-agent files).</summary>
/// <param name="RunStart">When the current stretch of activity began (gaps over the idle limit start a new one).</param>
public sealed record SessionInfo(AgentKind Agent, string Key, string Project, DateTimeOffset LastWrite, DateTimeOffset RunStart, bool IsWorking)
{
    public TimeSpan RunLength => LastWrite - RunStart;
}

/// <summary>A long run that just went quiet.</summary>
public sealed record FinishedRun(AgentKind Agent, string Project, TimeSpan Duration, DateTimeOffset At);

/// <summary>Everything the island shows for one agent.</summary>
public sealed record AgentSnapshot(
    AgentKind Agent,
    bool HasData,
    TokenCounts Today,
    double TodayCost,
    double WeekCost,
    bool HasUnpriced,
    IReadOnlyList<DayUsage> Days,
    UsageBlock? ActiveBlock,
    IReadOnlyList<ModelUsage> TopModels,
    IReadOnlyList<SessionInfo> Sessions,
    RateLimitInfo? PrimaryLimit,
    RateLimitInfo? SecondaryLimit)
{
    public string Name => AgentNames.Name(Agent);
    public SessionInfo? Working => Sessions.Where(s => s.IsWorking).MaxBy(s => s.LastWrite);
    public SessionInfo? Latest => Sessions.MaxBy(s => s.LastWrite);
}

public static class AgentFormat
{
    /// <summary>1234 → "1.2k", 4_500_000 → "4.5M".</summary>
    public static string Tokens(long n) => n switch
    {
        < 1_000 => n.ToString(System.Globalization.CultureInfo.InvariantCulture),
        < 10_000 => (n / 1_000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "k",
        < 1_000_000 => (n / 1_000).ToString(System.Globalization.CultureInfo.InvariantCulture) + "k",
        < 10_000_000 => (n / 1_000_000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "M",
        < 1_000_000_000 => (n / 1_000_000).ToString(System.Globalization.CultureInfo.InvariantCulture) + "M",
        _ => (n / 1_000_000_000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "B",
    };

    public static string Money(double usd) => usd switch
    {
        < 0.005 => "$0",
        < 100 => "$" + usd.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
        _ => "$" + usd.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>"2 h 10 min", "45 min", "under a minute".</summary>
    public static string Duration(TimeSpan t)
    {
        if (t < TimeSpan.FromMinutes(1)) return "under a minute";
        int h = (int)t.TotalHours, m = t.Minutes;
        if (h >= 24) return $"{h / 24} d {h % 24} h";
        return h > 0 ? (m > 0 ? $"{h} h {m} min" : $"{h} h") : $"{m} min";
    }

    /// <summary>The last folder name of a path, for either separator.</summary>
    public static string ProjectName(string? cwd)
    {
        if (string.IsNullOrWhiteSpace(cwd)) return "";
        var trimmed = cwd.Trim().TrimEnd('/', '\\');
        int i = trimmed.LastIndexOfAny(['/', '\\']);
        var name = i < 0 ? trimmed : trimmed[(i + 1)..];
        return name.Length == 0 || name.EndsWith(':') ? trimmed : name;
    }
}
