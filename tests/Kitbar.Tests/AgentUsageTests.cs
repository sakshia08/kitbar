// SPDX-License-Identifier: GPL-3.0-or-later
using Kitbar.Core.Agents;

namespace Kitbar.Tests;

public class AgentUsageTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 10, 9, 20, 0, TimeSpan.Zero);

    private static string ClaudeLine(string id, string time, string model = "claude-opus-5-5", int input = 10, int output = 100,
        int cacheWrite = 0, int cacheRead = 0, string? request = "req_1", string cwd = "/home/me/dev/kitbar") =>
        "{\"type\":\"assistant\",\"timestamp\":\"" + time + "\",\"cwd\":\"" + cwd + "\",\"sessionId\":\"s1\"," + (request is null ? "" : "\"requestId\":\"" + request + "\",")
        + "\"message\":{\"id\":\"" + id + "\",\"model\":\"" + model + "\",\"role\":\"assistant\",\"usage\":{\"input_tokens\":" + input + ",\"output_tokens\":" + output
        + ",\"cache_creation_input_tokens\":" + cacheWrite + ",\"cache_read_input_tokens\":" + cacheRead + "}}}";

    private static UsageEvent Ev(DateTimeOffset t, long output = 100, double? cost = 1, string model = "claude-opus-5-5") =>
        new(AgentKind.ClaudeCode, t, model, new TokenCounts(0, output, 0, 0), cost, "s");

    // ---- pricing ----

    [Theory]
    [InlineData("claude-opus-5-5", "claude-opus-5-5")]
    [InlineData("claude-opus-4-5-20251101", "claude-opus-4-5")]
    [InlineData("anthropic.claude-sonnet-5-5", "claude-sonnet-5-5")]
    [InlineData("claude-opus-4-8[1m]", "claude-opus-4-8")]
    [InlineData("claude-opus-4-1@20250805", "claude-opus-4-1")]
    [InlineData("GPT-5-Codex", "gpt-5-codex")]
    public void Normalizes_model_ids(string raw, string expected) => Assert.Equal(expected, AgentPricing.Normalize(raw));

    [Fact]
    public void Prices_claude_tokens_with_cache_rates()
    {
        // Opus 5.5: $4 in, $20 out, 5m write 1.25x, 1h write 2x, read 0.05x
        var t = new TokenCounts(1_000_000, 1_000_000, 2_000_000, 10_000_000);
        var cost = AgentPricing.Cost("claude-opus-5-5", t, cacheWrite1h: 1_000_000);
        Assert.Equal(4 + 20 + 5 + 8 + 2, cost!.Value, 6);
        Assert.Equal(2 * (4 + 20.0), AgentPricing.Cost("claude-opus-5-5", new TokenCounts(1_000_000, 1_000_000, 0, 0), fast: true)!.Value, 6);
    }

    [Fact]
    public void Longest_known_prefix_wins_and_unknown_models_have_no_price()
    {
        Assert.Equal(4, AgentPricing.Find("claude-opus-5-5-20260101")!.Input);
        Assert.Equal(5, AgentPricing.Find("claude-opus-5")!.Input);
        Assert.Equal(15, AgentPricing.Find("claude-opus-4-20250514")!.Input);
        Assert.Equal(5, AgentPricing.Find("claude-opus-4-8")!.Input);
        Assert.Null(AgentPricing.Find("claude-3-5-sonnet-20241022"));
        Assert.Null(AgentPricing.Find("some-local-model"));
        Assert.Null(AgentPricing.Find("gpt-5.9-turbo"));
        Assert.Null(AgentPricing.Cost("mystery", new TokenCounts(1, 1, 0, 0)));
        Assert.NotNull(AgentPricing.Find("gpt-5-codex"));
    }

    [Fact]
    public void Haiku_long_prompts_use_the_higher_rate_card()
    {
        var shortPrompt = AgentPricing.Cost("claude-haiku-5-5", new TokenCounts(100_000, 0, 0, 0))!.Value;
        var longPrompt = AgentPricing.Cost("claude-haiku-5-5", new TokenCounts(200_000, 0, 0, 0))!.Value;
        Assert.Equal(0.01, shortPrompt, 6);
        Assert.Equal(0.10, longPrompt, 6);
    }

    [Theory]
    [InlineData("claude-opus-5-5-20260101", "opus 5.5")]
    [InlineData("claude-sonnet-5", "sonnet 5")]
    [InlineData("claude-haiku-4-5-20251001", "haiku 4.5")]
    [InlineData("gpt-5-codex", "gpt-5-codex")]
    public void Display_names(string model, string expected) => Assert.Equal(expected, AgentPricing.DisplayName(model));

    // ---- Claude parser ----

    [Fact]
    public void Parses_claude_assistant_usage()
    {
        var line = ClaudeLogParser.Parse(ClaudeLine("msg_1", "2026-03-10T09:20:00.000Z", input: 5, output: 200, cacheWrite: 1000, cacheRead: 50_000), "sess")!;
        Assert.Equal("/home/me/dev/kitbar", line.Cwd);
        Assert.Equal("msg_1:req_1", line.DedupeKey);
        var u = line.Usage!;
        Assert.Equal(new TokenCounts(5, 200, 1000, 50_000), u.Tokens);
        Assert.Equal(T0, u.Timestamp);
        Assert.Equal("sess", u.Session);
        Assert.Equal((5 * 4 + 200 * 20 + 1000 * 5 + 50_000 * 0.2) / 1e6, u.Cost!.Value, 9);
    }

    [Fact]
    public void Prices_one_hour_cache_writes_from_the_breakdown()
    {
        var json = """{"type":"assistant","timestamp":"2026-03-10T09:20:00Z","message":{"id":"m","model":"claude-sonnet-5-5","usage":{"input_tokens":0,"output_tokens":0,"cache_creation_input_tokens":1000000,"cache_read_input_tokens":0,"cache_creation":{"ephemeral_1h_input_tokens":1000000,"ephemeral_5m_input_tokens":0}}}}""";
        Assert.Equal(4.0, ClaudeLogParser.Parse(json)!.Usage!.Cost!.Value, 6);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"type\":\"assistant\"")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"type\":\"assistant\",\"timestamp\":\"2026-03-10T09:20:00Z\",\"message\":{\"usage\":\"oops\"}}")]
    [InlineData("{\"type\":\"assistant\",\"timestamp\":\"yesterday-ish\",\"message\":{\"usage\":{\"output_tokens\":5}}}")]
    [InlineData("{\"type\":\"summary\",\"summary\":\"hello\"}")]
    public void Ignores_unusable_claude_lines(string json) => Assert.Null(ClaudeLogParser.Parse(json)?.Usage);

    [Fact]
    public void Keeps_cwd_from_non_usage_lines_and_skips_synthetic_messages()
    {
        var user = ClaudeLogParser.Parse("""{"type":"user","cwd":"C:\\dev\\app","message":{"role":"user","content":"hi"}}""")!;
        Assert.Equal(@"C:\dev\app", user.Cwd);
        Assert.Null(user.Usage);
        Assert.Null(ClaudeLogParser.Parse(ClaudeLine("m", "2026-03-10T09:20:00Z", model: "<synthetic>"))!.Usage);
    }

    [Fact]
    public void Unknown_claude_model_has_tokens_but_no_cost()
    {
        var u = ClaudeLogParser.Parse(ClaudeLine("m", "2026-03-10T09:20:00Z", model: "claude-future-9"))!.Usage!;
        Assert.Equal(100, u.Tokens.Output);
        Assert.Null(u.Cost);
    }

    // ---- Codex parser ----

    private const string CodexMeta = """{"timestamp":"2026-03-10T09:00:00Z","type":"session_meta","payload":{"id":"x","cwd":"/work/api-server","cli_version":"0.50.0"}}""";
    private const string CodexTurn = """{"timestamp":"2026-03-10T09:00:01Z","type":"turn_context","payload":{"cwd":"/work/api-server","model":"gpt-5-codex"}}""";

    private static string CodexTokens(string time, long input, long cached, long output, string limits = "null") =>
        "{\"timestamp\":\"" + time + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"total_token_usage\":{\"input_tokens\":" + input
        + ",\"cached_input_tokens\":" + cached + ",\"output_tokens\":" + output + ",\"reasoning_output_tokens\":0,\"total_tokens\":" + (input + output)
        + "},\"last_token_usage\":{\"input_tokens\":1,\"cached_input_tokens\":0,\"output_tokens\":1}},\"rate_limits\":" + limits + "}}";

    [Fact]
    public void Codex_usage_is_the_difference_between_running_totals()
    {
        var p = new CodexLogParser("rollout");
        Assert.Null(p.Parse(CodexMeta));
        Assert.Null(p.Parse(CodexTurn));
        Assert.Equal("/work/api-server", p.Cwd);
        Assert.Equal("gpt-5-codex", p.Model);

        var first = p.Parse(CodexTokens("2026-03-10T09:01:00Z", 1000, 400, 50))!;
        Assert.Equal(new TokenCounts(600, 50, 0, 400), first.Tokens);
        Assert.Equal(AgentKind.Codex, first.Agent);
        Assert.Equal((600 * 1.25 + 400 * 0.125 + 50 * 10) / 1e6, first.Cost!.Value, 9);

        Assert.Null(p.Parse(CodexTokens("2026-03-10T09:01:01Z", 1000, 400, 50))); // repeated event adds nothing
        var second = p.Parse(CodexTokens("2026-03-10T09:02:00Z", 3000, 1400, 80))!;
        Assert.Equal(new TokenCounts(1000, 30, 0, 1000), second.Tokens);
    }

    [Fact]
    public void Codex_reads_rate_limits_and_tolerates_odd_lines()
    {
        var p = new CodexLogParser();
        var limits = """{"primary":{"used_percent":42.5,"window_minutes":300,"resets_in_seconds":3600},"secondary":{"used_percent":10,"window_minutes":10080,"resets_at":1773200000}}""";
        p.Parse(CodexTokens("2026-03-10T09:01:00Z", 10, 0, 5, limits));
        Assert.Equal(42.5, p.Primary!.UsedPercent);
        Assert.Equal(300, p.Primary.WindowMinutes);
        Assert.Equal(new DateTimeOffset(2026, 3, 10, 10, 1, 0, TimeSpan.Zero), p.Primary.ResetsAt);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1773200000), p.Secondary!.ResetsAt);

        Assert.Null(p.Parse("""{"timestamp":"2026-03-10T09:01:00Z","type":"event_msg","payload":{"type":"token_count","info":null}}"""));
        Assert.Null(p.Parse("""{"type":"response_item","payload":{"type":"message"}}"""));
        Assert.Null(p.Parse("""{"id":"old-format","instructions":"x"}"""));
        Assert.Null(p.Parse("garbage"));
        // unknown model: tokens, no price
        Assert.Null(p.Parse(CodexTokens("2026-03-10T09:05:00Z", 20, 0, 9))!.Cost);
    }

    // ---- ledger: dedupe, blocks, summaries ----

    [Fact]
    public void Same_reply_on_several_lines_counts_once()
    {
        var ledger = new UsageLedger();
        foreach (var output in new[] { 10, 100, 100 })
        {
            var l = ClaudeLogParser.Parse(ClaudeLine("msg_1", "2026-03-10T09:20:00Z", output: output))!;
            ledger.Add(l.Usage!, l.DedupeKey);
        }
        var other = ClaudeLogParser.Parse(ClaudeLine("msg_2", "2026-03-10T09:21:00Z", output: 7, request: null))!;
        ledger.Add(other.Usage!, other.DedupeKey);
        Assert.Equal(2, ledger.Count);
        Assert.Equal(107, ledger.Events.Sum(e => e.Tokens.Output));
    }

    [Fact]
    public void Five_hour_blocks_start_on_the_hour_of_the_first_message()
    {
        var events = new[] { Ev(T0), Ev(T0.AddHours(2)), Ev(T0.AddHours(4.5)), Ev(T0.AddHours(5)), Ev(T0.AddHours(16)) };
        var blocks = UsageLedger.Blocks(events);
        Assert.Equal(3, blocks.Count);
        Assert.Equal(new DateTimeOffset(2026, 3, 10, 9, 0, 0, TimeSpan.Zero), blocks[0].Start);
        Assert.Equal(new DateTimeOffset(2026, 3, 10, 14, 0, 0, TimeSpan.Zero), blocks[0].End);
        Assert.Equal(3, blocks[0].Cost);
        Assert.Equal(new DateTimeOffset(2026, 3, 10, 14, 0, 0, TimeSpan.Zero), blocks[1].Start);
        Assert.Equal(T0.AddHours(5), blocks[1].LastEvent);

        var active = UsageLedger.ActiveBlock(events.Take(2), T0.AddHours(3))!;
        Assert.Equal(TimeSpan.FromMinutes(100), active.End - T0.AddHours(3));
        Assert.Null(UsageLedger.ActiveBlock(events.Take(2), T0.AddHours(6)));
    }

    [Fact]
    public void Snapshot_sums_today_week_and_models_in_local_days()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("plus2", TimeSpan.FromHours(2), "plus2", "plus2");
        var now = new DateTimeOffset(2026, 3, 10, 12, 0, 0, TimeSpan.Zero); // 14:00 local
        var ledger = new UsageLedger();
        ledger.Add(Ev(now.AddHours(-1), output: 10, cost: 2));
        ledger.Add(Ev(new DateTimeOffset(2026, 3, 9, 23, 0, 0, TimeSpan.Zero), output: 20, cost: 1)); // 01:00 local, today
        ledger.Add(Ev(now.AddDays(-3), output: 30, cost: 4, model: "claude-sonnet-5-5"));
        ledger.Add(Ev(now.AddDays(-6.4), output: 40, cost: null, model: "local-thing"));
        ledger.Add(Ev(now.AddDays(-7.5), output: 50, cost: 100)); // outside the 7 days

        var s = ledger.Snapshot(AgentKind.ClaudeCode, now, zone, []);
        Assert.True(s.HasData);
        Assert.Equal(30, s.Today.Output);
        Assert.Equal(3, s.TodayCost);
        Assert.Equal(7, s.WeekCost);
        Assert.True(s.HasUnpriced);
        Assert.Equal(7, s.Days.Count);
        Assert.Equal(new DateOnly(2026, 3, 10), s.Days[^1].Date);
        Assert.Equal(new DateOnly(2026, 3, 4), s.Days[0].Date);
        Assert.Equal(40, s.Days[0].Tokens.Output);
        Assert.Equal("sonnet 5.5", s.TopModels[0].Model);
        Assert.False(s.TopModels.Single(m => m.Model == "local-thing").Priced);
        Assert.NotNull(s.ActiveBlock);
    }

    [Fact]
    public void Prune_drops_events_older_than_retention()
    {
        var ledger = new UsageLedger();
        ledger.Add(Ev(T0.AddDays(-9)), "old");
        ledger.Add(Ev(T0.AddDays(-9)));
        ledger.Add(Ev(T0.AddDays(-1)), "new");
        ledger.Prune(T0);
        Assert.Equal(1, ledger.Count);
    }

    // ---- sessions ----

    [Fact]
    public void Long_run_that_goes_quiet_is_reported_once()
    {
        var t = new SessionTracker(AgentKind.ClaudeCode);
        for (int i = 0; i <= 12; i++) t.Observe("s1", "kitbar", T0.AddSeconds(i * 15)); // 3 minutes of writes
        var end = T0.AddMinutes(3);
        Assert.True(t.Sessions(end.AddSeconds(10)).Single().IsWorking);
        Assert.Empty(t.CollectFinished(end.AddSeconds(30)));
        Assert.Empty(t.CollectFinished(end + SessionTracker.QuietAfter - TimeSpan.FromSeconds(5))); // a long silent build isn't "done"

        var done = t.CollectFinished(end + SessionTracker.QuietAfter + TimeSpan.FromSeconds(1));
        var run = Assert.Single(done);
        Assert.Equal("kitbar", run.Project);
        Assert.Equal(TimeSpan.FromMinutes(3), run.Duration);
        Assert.Empty(t.CollectFinished(end + SessionTracker.QuietAfter + TimeSpan.FromSeconds(60)));
        Assert.False(t.Sessions(end + SessionTracker.QuietAfter + TimeSpan.FromSeconds(10)).Single().IsWorking);

        // new activity starts a new run
        t.Observe("s1", "kitbar", end.AddMinutes(10));
        var s = t.Sessions(end.AddMinutes(10).AddSeconds(5)).Single();
        Assert.True(s.IsWorking);
        Assert.Equal(end.AddMinutes(10), s.RunStart);
    }

    [Fact]
    public void Short_runs_and_stale_sessions_are_not_reported()
    {
        var t = new SessionTracker(AgentKind.Codex);
        t.Observe("short", "a", T0);
        t.Observe("short", "a", T0.AddSeconds(60));
        t.Observe("stale", "b", T0.AddHours(-3));
        Assert.Empty(t.CollectFinished(T0.AddMinutes(5)));
        Assert.Empty(t.CollectFinished(T0.AddMinutes(10)));
    }

    // ---- tail reader + scanner ----

    [Fact]
    public void Tail_reads_only_complete_new_lines()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "one\r\ntwo\nthr");
            var lines = new List<string>();
            long off = JsonlTail.Read(path, 0, _ => true, l => lines.Add(System.Text.Encoding.UTF8.GetString(l.Span)));
            Assert.Equal(new[] { "one", "two" }, lines);
            Assert.Equal(9, off);

            File.AppendAllText(path, "ee\nfour\n");
            lines.Clear();
            off = JsonlTail.Read(path, off, s => s.Length > 4, l => lines.Add(System.Text.Encoding.UTF8.GetString(l.Span)));
            Assert.Equal(new[] { "three" }, lines);
            Assert.Equal(new FileInfo(path).Length, off);

            File.WriteAllText(path, "x\n");
            Assert.Equal(-1, JsonlTail.Read(path, off, _ => true, _ => { }));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Scanner_reads_appended_lines_incrementally_and_dedupes_across_files()
    {
        var root = Directory.CreateTempSubdirectory("kitbar-agents-").FullName;
        try
        {
            var now = DateTimeOffset.UtcNow;
            string Ts(double minutesAgo) => now.AddMinutes(-minutesAgo).ToString("O");
            var proj = Directory.CreateDirectory(Path.Combine(root, "C--dev-my-app")).FullName;
            var file = Path.Combine(proj, "sess-1.jsonl");
            const string cwd = "/c/dev/my-app";
            File.WriteAllText(file, ClaudeLine("m1", Ts(30), output: 100, cwd: cwd) + "\n" + "{\"type\":\"user\",\"content\":\"" + new string('x', 5000) + "\"}\n");

            var scanner = new AgentLogScanner(AgentKind.ClaudeCode, [root]);
            scanner.Scan(now);
            Assert.Equal(1, scanner.Ledger.Count);

            // append a new reply, a duplicate of the first one, and a half-written line
            File.AppendAllText(file, ClaudeLine("m2", Ts(1), output: 50, cwd: cwd) + "\n" + ClaudeLine("m1", Ts(30), output: 100, cwd: cwd) + "\n{\"type\":\"assis");
            // a resumed session copies the same reply into a new file, plus a sub-agent file
            File.WriteAllText(Path.Combine(proj, "sess-2.jsonl"), ClaudeLine("m1", Ts(30), output: 100) + "\n");
            var sub = Directory.CreateDirectory(Path.Combine(proj, "sess-1", "subagents")).FullName;
            File.WriteAllText(Path.Combine(sub, "agent-a.jsonl"), ClaudeLine("m3", Ts(2), output: 5, request: "r9", cwd: cwd) + "\n");
            scanner.Scan(now);

            Assert.Equal(3, scanner.Ledger.Count);
            var snap = scanner.Snapshot(now, TimeZoneInfo.Utc);
            Assert.Equal(155, snap.Days.Sum(d => d.Tokens.Output));
            Assert.Equal(2, snap.Sessions.Count); // sess-1 (with its sub-agent) and sess-2
            Assert.Contains(snap.Sessions, s => s.Project == "my-app");

            scanner.Scan(now); // nothing new
            Assert.Equal(3, scanner.Ledger.Count);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Scanner_skips_files_untouched_for_over_a_week()
    {
        var root = Directory.CreateTempSubdirectory("kitbar-agents-").FullName;
        try
        {
            var day = Directory.CreateDirectory(Path.Combine(root, "2026", "01", "01")).FullName;
            var file = Path.Combine(day, "rollout-old.jsonl");
            File.WriteAllText(file, CodexMeta + "\n" + CodexTurn + "\n" + CodexTokens(DateTimeOffset.UtcNow.ToString("O"), 100, 0, 10) + "\n");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-20));
            var scanner = new AgentLogScanner(AgentKind.Codex, [root]);
            scanner.Scan(DateTimeOffset.UtcNow);
            Assert.Equal(0, scanner.FileCount);

            File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
            scanner.Scan(DateTimeOffset.UtcNow);
            Assert.Equal(1, scanner.Ledger.Count);
            Assert.Equal("api-server", scanner.Snapshot(DateTimeOffset.UtcNow, TimeZoneInfo.Utc).Sessions.Single().Project);
        }
        finally { Directory.Delete(root, true); }
    }

    // ---- locations + formatting ----

    [Fact]
    public void Finds_log_folders_from_env_or_home()
    {
        string? NoEnv(string _) => null;
        var home = Path.Combine("h", "me");
        Assert.Equal(new[] { Path.Combine(home, ".claude", "projects"), Path.Combine(home, ".config", "claude", "projects") },
            AgentLogLocations.ClaudeRoots(home, NoEnv));
        Assert.Equal(new[] { Path.Combine("a", "projects"), Path.Combine("b", "projects") },
            AgentLogLocations.ClaudeRoots(home, k => k == "CLAUDE_CONFIG_DIR" ? "a, b" : null));
        Assert.Equal(new[] { Path.Combine("cx", "sessions") }, AgentLogLocations.CodexRoots(home, k => k == "CODEX_HOME" ? "cx" : null));
        Assert.Equal(new[] { Path.Combine("custom", "projects") }, AgentLogLocations.ClaudeRoots(home, NoEnv, "custom", _ => true));
        Assert.Equal(new[] { "custom" }, AgentLogLocations.CodexRoots(home, NoEnv, "custom/", _ => false));
    }

    [Theory]
    [InlineData(@"C:\Users\me\dev\kitbar", "kitbar")]
    [InlineData("/home/me/api/", "api")]
    [InlineData("solo", "solo")]
    [InlineData(@"C:\", @"C:")]
    [InlineData(null, "")]
    public void Project_name_is_the_last_folder(string? cwd, string expected) => Assert.Equal(expected, AgentFormat.ProjectName(cwd));

    [Theory]
    [InlineData(950, "950")]
    [InlineData(1_234, "1.2k")]
    [InlineData(56_789, "56k")]
    [InlineData(4_500_000, "4.5M")]
    [InlineData(123_000_000, "123M")]
    public void Formats_tokens(long n, string expected) => Assert.Equal(expected, AgentFormat.Tokens(n));

    [Fact]
    public void Formats_durations_and_money()
    {
        Assert.Equal("2 h 10 min", AgentFormat.Duration(TimeSpan.FromMinutes(130)));
        Assert.Equal("12 min", AgentFormat.Duration(TimeSpan.FromMinutes(12.4)));
        Assert.Equal("under a minute", AgentFormat.Duration(TimeSpan.FromSeconds(20)));
        Assert.Equal("$3.40", AgentFormat.Money(3.4));
        Assert.Equal("$1,234", AgentFormat.Money(1234.4));
    }
}
