// SPDX-License-Identifier: GPL-3.0-or-later
namespace Kitbar.Core.Agents;

/// <summary>
/// Recent usage events for one agent, deduplicated, with the summaries the island shows
/// (today, the active 5-hour block, the last 7 days, top models).
/// </summary>
public sealed class UsageLedger
{
    public static readonly TimeSpan BlockLength = TimeSpan.FromHours(5);
    public static readonly TimeSpan Retention = TimeSpan.FromDays(8);

    private readonly Dictionary<string, UsageEvent> _keyed = new(StringComparer.Ordinal);
    private readonly List<UsageEvent> _unkeyed = new();

    public int Count => _keyed.Count + _unkeyed.Count;

    public IEnumerable<UsageEvent> Events => _keyed.Values.Concat(_unkeyed);

    /// <summary>
    /// Adds an event. Events with the same key are one reply written several times; the copy with the most output
    /// wins, since streaming writes can repeat a reply with growing counts.
    /// </summary>
    public void Add(UsageEvent e, string? key = null)
    {
        if (key is null) { _unkeyed.Add(e); return; }
        if (!_keyed.TryGetValue(key, out var existing) || e.Tokens.Output > existing.Tokens.Output
            || (e.Tokens.Output == existing.Tokens.Output && e.Tokens.Total > existing.Tokens.Total))
            _keyed[key] = e;
    }

    public void Clear() { _keyed.Clear(); _unkeyed.Clear(); }

    /// <summary>Drops events older than <see cref="Retention"/>.</summary>
    public void Prune(DateTimeOffset now)
    {
        var cutoff = now - Retention;
        _unkeyed.RemoveAll(e => e.Timestamp < cutoff);
        foreach (var k in _keyed.Where(kv => kv.Value.Timestamp < cutoff).Select(kv => kv.Key).ToList()) _keyed.Remove(k);
    }

    /// <summary>
    /// Claude-style 5-hour blocks: a block starts at the hour of the first message after the previous block ended
    /// (or after a 5-hour gap) and lasts 5 hours.
    /// </summary>
    public static IReadOnlyList<UsageBlock> Blocks(IEnumerable<UsageEvent> events)
    {
        var blocks = new List<UsageBlock>();
        DateTimeOffset start = default, end = default, last = default;
        TokenCounts tokens = default;
        double cost = 0;
        bool unpriced = false, open = false;
        foreach (var e in events.OrderBy(e => e.Timestamp))
        {
            if (!open || e.Timestamp >= end || e.Timestamp - last >= BlockLength)
            {
                if (open) blocks.Add(new UsageBlock(start, end, last, tokens, cost, unpriced));
                var t = e.Timestamp.ToUniversalTime();
                start = new DateTimeOffset(t.Year, t.Month, t.Day, t.Hour, 0, 0, TimeSpan.Zero);
                end = start + BlockLength;
                tokens = default; cost = 0; unpriced = false; open = true;
            }
            tokens += e.Tokens;
            if (e.Cost is { } c) cost += c; else unpriced = true;
            last = e.Timestamp;
        }
        if (open) blocks.Add(new UsageBlock(start, end, last, tokens, cost, unpriced));
        return blocks;
    }

    public static UsageBlock? ActiveBlock(IEnumerable<UsageEvent> events, DateTimeOffset now) =>
        Blocks(events).LastOrDefault() is { } b && b.IsActive(now) ? b : null;

    /// <summary>Summaries for the island card. Days are local calendar days, oldest first, ending today.</summary>
    public AgentSnapshot Snapshot(AgentKind agent, DateTimeOffset now, TimeZoneInfo zone, IReadOnlyList<SessionInfo> sessions,
        RateLimitInfo? primary = null, RateLimitInfo? secondary = null, int days = 7)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var first = today.AddDays(-(days - 1));
        var perDay = new Dictionary<DateOnly, (TokenCounts T, double C)>();
        var perModel = new Dictionary<string, (TokenCounts T, double C, bool P)>(StringComparer.Ordinal);
        bool unpriced = false;
        var events = Events.ToList();
        foreach (var e in events)
        {
            var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(e.Timestamp, zone).DateTime);
            if (day < first || day > today) continue;
            var d = perDay.GetValueOrDefault(day);
            perDay[day] = (d.T + e.Tokens, d.C + (e.Cost ?? 0));
            if (e.Cost is null) unpriced = true;
            var name = e.Model.Length == 0 ? "unknown" : AgentPricing.DisplayName(e.Model);
            var m = perModel.TryGetValue(name, out var mm) ? mm : (T: default(TokenCounts), C: 0.0, P: true);
            perModel[name] = (m.T + e.Tokens, m.C + (e.Cost ?? 0), m.P && e.Cost is not null);
        }
        var dayList = Enumerable.Range(0, days).Select(i => first.AddDays(i))
            .Select(d => perDay.TryGetValue(d, out var v) ? new DayUsage(d, v.T, v.C) : new DayUsage(d, default, 0)).ToList();
        var todayUsage = dayList[^1];
        var models = perModel.Select(kv => new ModelUsage(kv.Key, kv.Value.T, kv.Value.C, kv.Value.P))
            .OrderByDescending(m => m.Cost).ThenByDescending(m => m.Tokens.Total).Take(3).ToList();
        bool hasData = events.Count > 0 || sessions.Count > 0 || primary is not null;
        return new AgentSnapshot(agent, hasData, todayUsage.Tokens, todayUsage.Cost, dayList.Sum(d => d.Cost), unpriced,
            dayList, ActiveBlock(events, now), models, sessions, primary, secondary);
    }
}
