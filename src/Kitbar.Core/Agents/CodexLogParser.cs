// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;
using System.Text.Json;
using static Kitbar.Core.Agents.ClaudeLogParser;

namespace Kitbar.Core.Agents;

/// <summary>
/// Parses one Codex CLI rollout file (~/.codex/sessions/YYYY/MM/DD/rollout-*.jsonl), line by line.
/// Stateful: the model and cwd come from session_meta / turn_context lines, and token_count events carry running
/// totals, so usage is the difference from the previous total (which also ignores repeated events).
/// Unknown shapes are skipped.
/// </summary>
public sealed class CodexLogParser(string session = "")
{
    private Usage? _lastTotal;

    public string? Cwd { get; private set; }
    public string? Model { get; private set; }
    public RateLimitInfo? Primary { get; private set; }
    public RateLimitInfo? Secondary { get; private set; }
    public DateTimeOffset? RateLimitsAt { get; private set; }

    private readonly record struct Usage(long Input, long Cached, long Output)
    {
        public bool IsZero => Input == 0 && Cached == 0 && Output == 0;
        public static Usage operator -(Usage a, Usage b) => new(a.Input - b.Input, a.Cached - b.Cached, a.Output - b.Output);
        public bool AnyNegative => Input < 0 || Cached < 0 || Output < 0;
    }

    public static bool MightMatter(ReadOnlySpan<byte> line) =>
        line.IndexOf("token_count"u8) >= 0 || line.IndexOf("session_meta"u8) >= 0 || line.IndexOf("turn_context"u8) >= 0
        || line.IndexOf("rate_limits"u8) >= 0;

    public UsageEvent? Parse(string line) => Parse(Encoding.UTF8.GetBytes(line));

    /// <summary>Returns a usage event for token_count lines that add usage; updates cwd/model/limits otherwise.</summary>
    public UsageEvent? Parse(ReadOnlyMemory<byte> line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line, new JsonDocumentOptions { AllowTrailingCommas = true, MaxDepth = 256 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object) return null;
            string? type = Str(root, "type");

            if (type is "session_meta" or "turn_context")
            {
                if (Str(payload, "cwd") is { Length: > 0 } cwd) Cwd = cwd;
                if (Str(payload, "model") is { Length: > 0 } model) Model = model;
                return null;
            }
            if (type != "event_msg") return null;
            TryTime(root, out var time);

            if (payload.TryGetProperty("rate_limits", out var limits) && limits.ValueKind == JsonValueKind.Object)
            {
                var at = time == default ? DateTimeOffset.UtcNow : time;
                var primary = Limit(limits, "primary", at);
                var secondary = Limit(limits, "secondary", at);
                if (primary is not null || secondary is not null)
                {
                    Primary = primary;
                    Secondary = secondary;
                    RateLimitsAt = at;
                }
            }

            if (Str(payload, "type") != "token_count" || time == default) return null;
            if (!payload.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object) return null;
            if (Str(info, "model") is { Length: > 0 } infoModel) Model = infoModel;

            Usage? total = ReadUsage(info, "total_token_usage");
            Usage? last = ReadUsage(info, "last_token_usage");
            Usage delta;
            if (total is { } t)
            {
                delta = _lastTotal is { } prev ? t - prev : t;
                if (delta.AnyNegative) delta = last ?? t; // totals restarted
                _lastTotal = t;
            }
            else if (last is { } l) delta = l;
            else return null;
            if (delta.IsZero || delta.AnyNegative) return null;

            // OpenAI usage: cached input is part of input, reasoning output is part of output.
            long cached = Math.Min(delta.Cached, delta.Input);
            var tokens = new TokenCounts(delta.Input - cached, delta.Output, 0, cached);
            string current = Model ?? "";
            return new UsageEvent(AgentKind.Codex, time, current, tokens, AgentPricing.Cost(current, tokens), session);
        }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private static Usage? ReadUsage(JsonElement info, string name)
    {
        if (!info.TryGetProperty(name, out var u) || u.ValueKind != JsonValueKind.Object) return null;
        return new Usage(Long(u, "input_tokens"), Long(u, "cached_input_tokens"), Long(u, "output_tokens"));
    }

    private static RateLimitInfo? Limit(JsonElement limits, string name, DateTimeOffset at)
    {
        if (!limits.TryGetProperty(name, out var l) || l.ValueKind != JsonValueKind.Object) return null;
        if (!l.TryGetProperty("used_percent", out var used) || used.ValueKind != JsonValueKind.Number) return null;
        int window = (int)Long(l, "window_minutes");
        DateTimeOffset? resets = null;
        if (l.TryGetProperty("resets_at", out var ra))
        {
            if (ra.ValueKind == JsonValueKind.Number && ra.TryGetInt64(out var epoch) && epoch > 0)
                resets = DateTimeOffset.FromUnixTimeSeconds(epoch);
            else if (ra.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(ra.GetString(), System.Globalization.CultureInfo.InvariantCulture,
                         System.Globalization.DateTimeStyles.AssumeUniversal, out var r))
                resets = r;
        }
        if (resets is null && l.TryGetProperty("resets_in_seconds", out var rin) && rin.ValueKind == JsonValueKind.Number)
            resets = at.AddSeconds(rin.GetDouble());
        return new RateLimitInfo(Math.Clamp(used.GetDouble(), 0, 100), window, resets);
    }
}
