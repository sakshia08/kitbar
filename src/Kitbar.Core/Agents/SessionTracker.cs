// SPDX-License-Identifier: GPL-3.0-or-later
namespace Kitbar.Core.Agents;

/// <summary>
/// Decides which sessions are working (their log grew recently) and when a long run finished
/// (it ran at least <see cref="LongRun"/> and then stayed quiet for <see cref="QuietAfter"/>).
/// Fed with each session's last write time on every refresh.
/// </summary>
public sealed class SessionTracker(AgentKind agent)
{
    public static readonly TimeSpan WorkingWindow = TimeSpan.FromSeconds(90);
    // Long tool calls (builds, test runs) write nothing for minutes, so wait a while before calling a run finished.
    public static readonly TimeSpan QuietAfter = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan LongRun = TimeSpan.FromMinutes(2);

    private sealed class State
    {
        public string Project = "";
        public DateTimeOffset LastWrite;
        public DateTimeOffset RunStart;
        public bool Notified;
    }

    private readonly Dictionary<string, State> _sessions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Records a session's latest write. A write more than <see cref="WorkingWindow"/> after the previous one starts a
    /// new run. Sessions seen for the first time start their run at that write.
    /// </summary>
    public void Observe(string key, string project, DateTimeOffset lastWrite)
    {
        if (!_sessions.TryGetValue(key, out var s))
        {
            _sessions[key] = new State { Project = project, LastWrite = lastWrite, RunStart = lastWrite, Notified = false };
            return;
        }
        if (project.Length > 0) s.Project = project;
        if (lastWrite <= s.LastWrite) return;
        if (lastWrite - s.LastWrite > WorkingWindow || s.Notified)
        {
            s.RunStart = lastWrite;
            s.Notified = false;
        }
        s.LastWrite = lastWrite;
    }

    /// <summary>Runs that just finished; each is reported once.</summary>
    public IReadOnlyList<FinishedRun> CollectFinished(DateTimeOffset now)
    {
        var done = new List<FinishedRun>();
        foreach (var s in _sessions.Values)
        {
            if (s.Notified) continue;
            var quiet = now - s.LastWrite;
            if (quiet < QuietAfter) continue;
            if (quiet <= QuietAfter + WorkingWindow && s.LastWrite - s.RunStart >= LongRun)
                done.Add(new FinishedRun(agent, s.Project, s.LastWrite - s.RunStart, now));
            s.Notified = true; // short runs and stale sessions are settled silently
        }
        return done;
    }

    /// <summary>Sessions written within the retention window, newest first.</summary>
    public IReadOnlyList<SessionInfo> Sessions(DateTimeOffset now, TimeSpan? within = null)
    {
        var cutoff = now - (within ?? TimeSpan.FromDays(1));
        return _sessions.Where(kv => kv.Value.LastWrite >= cutoff)
            .Select(kv => new SessionInfo(agent, kv.Key, kv.Value.Project, kv.Value.LastWrite, kv.Value.RunStart,
                IsWorking: now - kv.Value.LastWrite < WorkingWindow && !kv.Value.Notified))
            .OrderByDescending(s => s.LastWrite).ToList();
    }

    public void Forget(DateTimeOffset olderThan)
    {
        foreach (var k in _sessions.Where(kv => kv.Value.LastWrite < olderThan).Select(kv => kv.Key).ToList()) _sessions.Remove(k);
    }

    public void Clear() => _sessions.Clear();
}
