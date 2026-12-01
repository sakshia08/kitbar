// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;
using System.Text.Json;

namespace Kitbar.Core.Agents;

/// <summary>What one Claude Code transcript line contributes.</summary>
/// <param name="DedupeKey">message.id + requestId; the same reply is often written on several lines.</param>
public sealed record ClaudeLine(string? Cwd, UsageEvent? Usage, string? DedupeKey);

/// <summary>
/// Parses Claude Code transcript lines (~/.claude/projects/&lt;project&gt;/&lt;session&gt;.jsonl).
/// Assistant lines carry message.model and message.usage; most other lines carry cwd. Unknown shapes return null.
/// </summary>
public static class ClaudeLogParser
{
    private static ReadOnlySpan<byte> UsageMarker => "\"usage\""u8;
    private static ReadOnlySpan<byte> CwdMarker => "\"cwd\""u8;

    /// <summary>Cheap byte check so huge tool-output lines are never parsed as JSON.</summary>
    public static bool MightMatter(ReadOnlySpan<byte> line, bool needCwd) =>
        line.IndexOf(UsageMarker) >= 0 || (needCwd && line.IndexOf(CwdMarker) >= 0);

    public static ClaudeLine? Parse(string line, string session = "") => Parse(Encoding.UTF8.GetBytes(line), session);

    public static ClaudeLine? Parse(ReadOnlyMemory<byte> line, string session = "")
    {
        try
        {
            using var doc = JsonDocument.Parse(line, new JsonDocumentOptions { AllowTrailingCommas = true, MaxDepth = 256 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string? cwd = Str(root, "cwd");

            if (Str(root, "type") != "assistant"
                || !root.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object
                || !msg.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object
                || !TryTime(root, out var time))
                return cwd is null ? null : new ClaudeLine(cwd, null, null);

            string model = Str(msg, "model") ?? "";
            if (model.StartsWith('<')) return cwd is null ? null : new ClaudeLine(cwd, null, null); // "<synthetic>" placeholders

            var tokens = new TokenCounts(
                Long(usage, "input_tokens"), Long(usage, "output_tokens"),
                Long(usage, "cache_creation_input_tokens"), Long(usage, "cache_read_input_tokens"));
            if (tokens.IsZero) return cwd is null ? null : new ClaudeLine(cwd, null, null);

            long write1h = usage.TryGetProperty("cache_creation", out var cc) && cc.ValueKind == JsonValueKind.Object
                ? Long(cc, "ephemeral_1h_input_tokens") : 0;
            bool fast = Str(usage, "speed") == "fast";
            var cost = AgentPricing.Cost(model, tokens, write1h, fast);

            string? id = Str(msg, "id");
            string? request = Str(root, "requestId");
            string? key = id is null ? null : request is null ? id : id + ":" + request;
            return new ClaudeLine(cwd, new UsageEvent(AgentKind.ClaudeCode, time, model, tokens, cost, session), key);
        }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    internal static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    internal static long Long(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return Math.Max(0, n);
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) return Math.Max(0, (long)d);
        return 0;
    }

    internal static bool TryTime(JsonElement e, out DateTimeOffset time)
    {
        time = default;
        return Str(e, "timestamp") is { } s && DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out time);
    }
}
