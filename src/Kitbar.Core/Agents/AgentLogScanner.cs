// SPDX-License-Identifier: GPL-3.0-or-later
namespace Kitbar.Core.Agents;

/// <summary>Where each agent keeps its local transcripts.</summary>
public static class AgentLogLocations
{
    /// <summary>
    /// Claude Code: &lt;config&gt;/projects for each dir in CLAUDE_CONFIG_DIR (comma separated), else ~/.claude and
    /// ~/.config/claude. An override folder may be the config dir or the projects dir itself.
    /// </summary>
    public static IReadOnlyList<string> ClaudeRoots(string home, Func<string, string?> env, string? overridePath = null, Func<string, bool>? dirExists = null)
    {
        dirExists ??= Directory.Exists;
        // Several folders may be given separated by ';' (e.g. Windows plus a WSL distro: \\wsl.localhost\Ubuntu\root\.claude).
        if (!string.IsNullOrWhiteSpace(overridePath))
            return overridePath.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(p => WithChild(p, "projects", dirExists)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var configured = env("CLAUDE_CONFIG_DIR");
        var bases = !string.IsNullOrWhiteSpace(configured)
            ? configured.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [Path.Combine(home, ".claude"), Path.Combine(home, ".config", "claude")];
        return bases.Select(b => Path.Combine(b, "projects")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Codex: $CODEX_HOME/sessions, else ~/.codex/sessions. An override may be the Codex home or its sessions dir.</summary>
    public static IReadOnlyList<string> CodexRoots(string home, Func<string, string?> env, string? overridePath = null, Func<string, bool>? dirExists = null)
    {
        dirExists ??= Directory.Exists;
        if (!string.IsNullOrWhiteSpace(overridePath)) return [WithChild(overridePath.Trim(), "sessions", dirExists)];
        var configured = env("CODEX_HOME");
        var root = !string.IsNullOrWhiteSpace(configured) ? configured.Trim() : Path.Combine(home, ".codex");
        return [Path.Combine(root, "sessions")];
    }

    private static string WithChild(string dir, string child, Func<string, bool> dirExists)
    {
        var trimmed = dir.TrimEnd('/', '\\');
        var nested = Path.Combine(trimmed, child);
        return dirExists(nested) ? nested : trimmed;
    }

    /// <summary>"C--Users-me-dev-kitbar" → "kitbar" (a lossy fallback when no line carried a cwd).</summary>
    public static string ProjectFromClaudeDir(string dirName)
    {
        var trimmed = dirName.TrimEnd('-');
        int i = trimmed.LastIndexOf('-');
        return i < 0 ? trimmed : trimmed[(i + 1)..];
    }
}

/// <summary>
/// Incrementally reads one agent's transcript folders: remembers each file's offset so a refresh only parses the
/// bytes appended since the last one, skips files untouched for <see cref="UsageLedger.Retention"/>, and keeps the
/// usage ledger and session tracker up to date. Not thread safe; use from one background task.
/// </summary>
public sealed class AgentLogScanner(AgentKind agent, IReadOnlyList<string> roots)
{
    private sealed class FileState
    {
        public required string Session;
        public required string Fallback;
        public long Offset;
        public long Length = -1;
        public DateTime LastWriteUtc;
        public string? Cwd;
        public CodexLogParser? Codex;
    }

    private readonly Dictionary<string, FileState> _files = new(StringComparer.OrdinalIgnoreCase);

    public AgentKind Agent { get; } = agent;
    public IReadOnlyList<string> Roots { get; } = roots;
    public UsageLedger Ledger { get; } = new();
    public SessionTracker Tracker { get; } = new(agent);
    public int FileCount => _files.Count;

    /// <summary>True when at least one root folder exists.</summary>
    public bool Found => Roots.Any(Directory.Exists);

    public void Scan(DateTimeOffset now)
    {
        var cutoff = (now - UsageLedger.Retention).UtcDateTime;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in Roots)
        {
            if (!Directory.Exists(root)) continue;
            IEnumerable<FileInfo> files;
            try
            {
                files = new DirectoryInfo(root).EnumerateFiles("*.jsonl", new EnumerationOptions
                {
                    RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6,
                    AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            foreach (var f in Safe(files))
            {
                try { ScanFile(root, f, now, cutoff, seen); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        foreach (var gone in _files.Keys.Where(k => !seen.Contains(k)).ToList()) _files.Remove(gone);
        Ledger.Prune(now);
        Tracker.Forget(now - UsageLedger.Retention);
    }

    private void ScanFile(string root, FileInfo f, DateTimeOffset now, DateTime cutoff, HashSet<string> seen)
    {
        if (f.LastWriteTimeUtc < cutoff) return;
        // directory listings can lag for files another process keeps open; ask the file itself when recent
        if (f.LastWriteTimeUtc > now.UtcDateTime.AddDays(-1)) f.Refresh();
        seen.Add(f.FullName);

        if (!_files.TryGetValue(f.FullName, out var state))
        {
            var (session, fallback) = SessionKey(root, f);
            state = new FileState { Session = session, Fallback = fallback, Codex = Agent == AgentKind.Codex ? new CodexLogParser(session) : null };
            _files[f.FullName] = state;
        }
        bool isNew = state.Length < 0;
        bool changed = f.Length != state.Length || f.LastWriteTimeUtc != state.LastWriteUtc;
        var lastWrite = new DateTimeOffset(DateTime.SpecifyKind(f.LastWriteTimeUtc, DateTimeKind.Utc));

        if (changed)
        {
            long offset = Read(f.FullName, state);
            if (offset < 0)
            {
                // rewritten from scratch: start over (keyed events dedupe themselves)
                state.Offset = 0;
                state.Codex = Agent == AgentKind.Codex ? new CodexLogParser(state.Session) : null;
                offset = Read(f.FullName, state);
            }
            if (offset >= 0)
            {
                // it grew while the listing still shows an old time: treat it as written now
                if (!isNew && offset > state.Offset && lastWrite < now - SessionTracker.QuietAfter) lastWrite = now;
                state.Offset = offset;
            }
            state.Length = f.Length;
            state.LastWriteUtc = f.LastWriteTimeUtc;
        }
        Tracker.Observe(state.Session, Project(state), lastWrite);
    }

    private long Read(string path, FileState state)
    {
        if (Agent == AgentKind.ClaudeCode)
        {
            return JsonlTail.Read(path, state.Offset, span => ClaudeLogParser.MightMatter(span, state.Cwd is null), line =>
            {
                if (ClaudeLogParser.Parse(line, state.Session) is not { } parsed) return;
                if (parsed.Cwd is { Length: > 0 } cwd) state.Cwd = cwd;
                if (parsed.Usage is { } u) Ledger.Add(u, parsed.DedupeKey);
            });
        }
        var codex = state.Codex!;
        return JsonlTail.Read(path, state.Offset, CodexLogParser.MightMatter, line =>
        {
            if (codex.Parse(line) is { } u) Ledger.Add(u, $"{state.Session}|{u.Timestamp.UtcTicks}|{u.Tokens.Total}");
            if (codex.Cwd is { Length: > 0 } cwd) state.Cwd = cwd;
        });
    }

    private static string Project(FileState s) =>
        s.Cwd is { Length: > 0 } cwd ? AgentFormat.ProjectName(cwd) : s.Fallback;

    /// <summary>
    /// Claude: "&lt;project dir&gt;/&lt;session&gt;" so a session's sub-agent files (…/&lt;session&gt;/subagents/*.jsonl) count as
    /// the session. Codex: the file itself.
    /// </summary>
    private (string Session, string Fallback) SessionKey(string root, FileInfo f)
    {
        if (Agent == AgentKind.Codex) return (f.FullName, "");
        var rel = Path.GetRelativePath(root, f.FullName).Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (rel.Length < 2) return (f.FullName, "");
        var session = rel.Length == 2 ? Path.GetFileNameWithoutExtension(rel[1]) : rel[1];
        return (root + "|" + rel[0] + "/" + session, AgentLogLocations.ProjectFromClaudeDir(rel[0]));
    }

    /// <summary>The newest plan-limit reading across files (Codex only).</summary>
    public (RateLimitInfo? Primary, RateLimitInfo? Secondary) Limits(DateTimeOffset now)
    {
        var best = _files.Values.Select(s => s.Codex).Where(c => c?.RateLimitsAt is not null).MaxBy(c => c!.RateLimitsAt);
        if (best is null) return (null, null);
        // a reading whose window already reset says nothing about now
        static RateLimitInfo? Fresh(RateLimitInfo? r, DateTimeOffset now) => r is { ResetsAt: { } at } && at <= now ? null : r;
        return (Fresh(best.Primary, now), Fresh(best.Secondary, now));
    }

    public AgentSnapshot Snapshot(DateTimeOffset now, TimeZoneInfo zone)
    {
        var (primary, secondary) = Limits(now);
        return Ledger.Snapshot(Agent, now, zone, Tracker.Sessions(now), primary, secondary);
    }

    /// <summary>Enumerates while swallowing errors from folders that vanish mid-walk.</summary>
    private static IEnumerable<FileInfo> Safe(IEnumerable<FileInfo> files)
    {
        using var e = files.GetEnumerator();
        while (true)
        {
            FileInfo current;
            try
            {
                if (!e.MoveNext()) yield break;
                current = e.Current;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
            yield return current;
        }
    }
}
