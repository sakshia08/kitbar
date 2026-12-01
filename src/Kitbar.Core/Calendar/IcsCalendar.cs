// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace Kitbar.Core.Calendar;

/// <summary>Reads iCalendar (RFC 5545) text and expands its events into local-time occurrences.</summary>
public static class IcsParser
{
    /// <summary>Occurrences overlapping [fromLocal, toLocal), sorted by start. Never throws; broken events are skipped.</summary>
    /// <param name="local">The zone results are expressed in; defaults to the machine's local zone.</param>
    public static IReadOnlyList<CalendarEvent> Expand(string ics, DateTime fromLocal, DateTime toLocal, TimeZoneInfo? local = null) =>
        IcsCalendar.Parse(ics, local).Expand(fromLocal, toLocal);

    /// <summary>Joins folded lines (a line starting with a space or tab continues the previous one).</summary>
    public static List<string> Unfold(string text)
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(text)) return lines;
        var current = new StringBuilder();
        bool has = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.EndsWith('\r') ? raw[..^1] : raw;
            if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t'))
            {
                if (has) current.Append(line, 1, line.Length - 1);
                continue;
            }
            if (has) lines.Add(current.ToString());
            current.Clear().Append(line);
            has = true;
        }
        if (has) lines.Add(current.ToString());
        if (lines.Count > 0 && lines[0].Length > 0 && lines[0][0] == '\uFEFF') lines[0] = lines[0][1..];
        return lines;
    }

    /// <summary>Undoes TEXT escaping: \n \N \, \; \\.</summary>
    public static string Unescape(string s)
    {
        if (s.IndexOf('\\') < 0) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\\' && i + 1 < s.Length)
            {
                char n = s[++i];
                sb.Append(n switch { 'n' or 'N' => '\n', _ => n });
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }
}

/// <summary>A parsed calendar; immutable, so <see cref="Expand"/> can be called from any thread.</summary>
public sealed class IcsCalendar
{
    private const int MaxOccurrences = 20_000;
    private const int MaxPeriods = 200_000;

    private readonly List<VEvent> _events;
    private readonly TimeZoneInfo _local;

    private IcsCalendar(List<VEvent> events, TimeZoneInfo local) { _events = events; _local = local; }

    /// <summary>Number of VEVENT components that parsed (masters and overrides).</summary>
    public int EventCount => _events.Count;

    public static IcsCalendar Parse(string? ics, TimeZoneInfo? local = null)
    {
        local ??= TimeZoneInfo.Local;
        var events = new List<VEvent>();
        try
        {
            VEvent? cur = null;
            int nested = 0;
            bool broken = false;
            foreach (var line in IcsParser.Unfold(ics ?? ""))
            {
                var cl = ContentLine.Parse(line);
                if (cl is null) continue;
                if (cl.Name == "BEGIN")
                {
                    if (cur is null && cl.Value.Trim().Equals("VEVENT", StringComparison.OrdinalIgnoreCase)) { cur = new VEvent(); nested = 0; broken = false; }
                    else if (cur is not null) nested++;
                    continue;
                }
                if (cl.Name == "END")
                {
                    if (cur is null) continue;
                    if (nested > 0) { nested--; continue; }
                    if (!broken && cur.Start is not null) events.Add(cur);
                    cur = null;
                    continue;
                }
                if (cur is null || nested > 0 || broken) continue;
                try { cur.Apply(cl, local); }
                catch { broken = true; }
            }
        }
        catch { /* keep what parsed */ }
        return new IcsCalendar(events, local);
    }

    public IReadOnlyList<CalendarEvent> Expand(DateTime fromLocal, DateTime toLocal)
    {
        var result = new List<CalendarEvent>();
        if (toLocal <= fromLocal) return result;

        var overrides = new Dictionary<string, List<VEvent>>(StringComparer.Ordinal);
        foreach (var e in _events)
            if (e.RecurrenceId is not null)
            {
                if (!overrides.TryGetValue(e.Uid, out var list)) overrides[e.Uid] = list = [];
                list.Add(e);
            }
        var masterUids = new HashSet<string>(_events.Where(e => e.RecurrenceId is null).Select(e => e.Uid), StringComparer.Ordinal);

        foreach (var e in _events)
        {
            if (result.Count >= MaxOccurrences) break;
            try
            {
                if (e.RecurrenceId is null)
                {
                    if (e.Cancelled) continue;
                    overrides.TryGetValue(e.Uid, out var ovs);
                    ExpandMaster(e, ovs, fromLocal, toLocal, result);
                    if (ovs is not null)
                        foreach (var o in ovs)
                            if (!o.Cancelled) AddSingle(o, fromLocal, toLocal, result);
                }
                else if (!masterUids.Contains(e.Uid) && !e.Cancelled)
                    AddSingle(e, fromLocal, toLocal, result); // an instance without its series (e.g. one shared occurrence)
            }
            catch { /* skip this event */ }
        }

        result.Sort((a, b) =>
        {
            int c = a.Start.CompareTo(b.Start);
            if (c != 0) return c;
            c = b.AllDay.CompareTo(a.AllDay);
            return c != 0 ? c : string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase);
        });
        return result;
    }

    private void AddSingle(VEvent e, DateTime from, DateTime to, List<CalendarEvent> result)
    {
        var ev = Make(e, e.Start!.Value.Wall, e.Start.Value);
        if (ev.Overlaps(from, to)) result.Add(ev);
    }

    private void ExpandMaster(VEvent e, List<VEvent>? overrides, DateTime from, DateTime to, List<CalendarEvent> result)
    {
        var start = e.Start!.Value;
        bool allDay = start.IsDate;

        var exTimes = new HashSet<DateTime>();
        var exDays = new HashSet<DateTime>();
        void Exclude(IcsTime t)
        {
            if (t.IsDate || allDay) exDays.Add(allDay && !t.IsDate ? ToLocal(t).Date : t.Wall.Date);
            else exTimes.Add(ToLocal(t));
        }
        foreach (var x in e.ExDates) Exclude(x);
        if (overrides is not null) foreach (var o in overrides) Exclude(o.RecurrenceId!.Value);

        bool Skip(DateTime occLocal) => exTimes.Contains(occLocal) || exDays.Contains(occLocal.Date);

        var seen = new HashSet<DateTime>();
        void Emit(DateTime wall)
        {
            var ev = Make(e, wall, start);
            if (!seen.Add(ev.Start) || Skip(ev.Start)) return;
            if (ev.Overlaps(from, to)) result.Add(ev);
        }

        // Wall-clock limit (zone offsets differ by < 1 day, so pad generously).
        var stopWall = to.AddDays(2);
        var rule = e.RRule is null ? null : RRule.Parse(e.RRule);
        if (rule is null) Emit(start.Wall);
        else
        {
            foreach (var wall in rule.Walls(start.Wall, w => PastUntil(rule.Until, w, start), stopWall))
            {
                if (result.Count >= MaxOccurrences) return;
                var startLocal = allDay ? wall : ToLocal(wall, start.Zone);
                if (startLocal >= to) break;
                Emit(wall);
            }
        }
        foreach (var r in e.RDates)
        {
            if (allDay) Emit(r.Wall.Date);
            else if (r.IsDate) Emit(r.Wall.Date + start.Wall.TimeOfDay);
            else Emit(ZoneOf(r).Id == ZoneOf(start).Id ? r.Wall : Convert(r.Wall, ZoneOf(r), ZoneOf(start)));
        }
    }

    private bool PastUntil(IcsTime? until, DateTime wall, IcsTime start)
    {
        if (until is not { } u) return false;
        if (start.IsDate) return wall.Date > (u.IsDate || u.Zone is null ? u.Wall.Date : ToLocal(u).Date);
        if (u.IsDate) return wall > u.Wall.Date.AddDays(1).AddTicks(-1);
        if (u.Zone is null) return wall > u.Wall;
        return Convert(wall, ZoneOf(start), TimeZoneInfo.Utc) > Convert(u.Wall, u.Zone, TimeZoneInfo.Utc);
    }

    private CalendarEvent Make(VEvent e, DateTime wall, IcsTime start)
    {
        if (start.IsDate)
        {
            var s = wall.Date;
            int days = 1;
            if (e.Duration is { } d) days = Math.Max(1, (int)Math.Ceiling(d.TotalDays));
            else if (e.End is { } end) days = Math.Max(1, (int)(end.Wall.Date - start.Wall.Date).TotalDays);
            return new CalendarEvent(e.Uid, e.Title, e.Location, e.Description, s, s.AddDays(days), true);
        }
        var duration = TimeSpan.Zero;
        if (e.Duration is { } dur) duration = dur;
        else if (e.End is { } end)
            duration = Convert(end.Wall, ZoneOf(end), TimeZoneInfo.Utc) - Convert(start.Wall, ZoneOf(start), TimeZoneInfo.Utc);
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
        var local = ToLocal(wall, start.Zone);
        return new CalendarEvent(e.Uid, e.Title, e.Location, e.Description, local, local + duration, false);
    }

    private TimeZoneInfo ZoneOf(IcsTime t) => t.Zone ?? _local;
    private DateTime ToLocal(IcsTime t) => t.IsDate ? t.Wall : ToLocal(t.Wall, t.Zone);
    private DateTime ToLocal(DateTime wall, TimeZoneInfo? zone) => Convert(wall, zone ?? _local, _local);

    private static DateTime Convert(DateTime wall, TimeZoneInfo from, TimeZoneInfo to)
    {
        wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        if (from.Id == to.Id) return wall;
        try
        {
            if (from.IsInvalidTime(wall)) wall = wall.AddHours(1); // inside a DST gap
            return DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(wall, from, to), DateTimeKind.Unspecified);
        }
        catch { return wall; }
    }

    // ---- model ----

    internal readonly record struct IcsTime(DateTime Wall, TimeZoneInfo? Zone, bool IsDate)
    {
        private static readonly ConcurrentDictionary<string, TimeZoneInfo?> Zones = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Parses DATE or DATE-TIME values. Zone null means floating (local).</summary>
        public static bool TryParse(string value, string? tzid, out IcsTime t)
        {
            t = default;
            var v = value.Trim();
            if (v.Length >= 8 && TryDate(v.AsSpan(0, 8), out var date))
            {
                if (v.Length == 8) { t = new IcsTime(date, null, true); return true; }
                if (v.Length >= 15 && (v[8] == 'T' || v[8] == 't') && TryTime(v.AsSpan(9, 6), out var tod))
                {
                    bool utc = v.Length >= 16 && (v[15] == 'Z' || v[15] == 'z');
                    var zone = utc ? TimeZoneInfo.Utc : string.IsNullOrWhiteSpace(tzid) ? null : FindZone(tzid);
                    t = new IcsTime(date + tod, zone, false);
                    return true;
                }
            }
            return false;
        }

        private static bool TryDate(ReadOnlySpan<char> s, out DateTime d) =>
            DateTime.TryParseExact(s, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d);

        private static bool TryTime(ReadOnlySpan<char> s, out TimeSpan t)
        {
            t = default;
            if (!int.TryParse(s[..2], NumberStyles.None, CultureInfo.InvariantCulture, out int h) ||
                !int.TryParse(s.Slice(2, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int m) ||
                !int.TryParse(s.Slice(4, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int sec)) return false;
            if (h > 23 || m > 59 || sec > 60) return false;
            t = new TimeSpan(h, m, Math.Min(sec, 59));
            return true;
        }

        public static TimeZoneInfo? FindZone(string tzid) => Zones.GetOrAdd(tzid.Trim().Trim('"'), id =>
        {
            if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var z)) return z;
            // e.g. "/mozilla.org/20050126_1/America/New_York": try the tail segments.
            var parts = id.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 1; i < parts.Length; i++)
                if (TimeZoneInfo.TryFindSystemTimeZoneById(string.Join('/', parts[i..]), out z)) return z;
            return null;
        });
    }

    private sealed class ContentLine(string name, Dictionary<string, string> parameters, string value)
    {
        public string Name { get; } = name;
        public Dictionary<string, string> Params { get; } = parameters;
        public string Value { get; } = value;

        public string? Param(string key) => Params.TryGetValue(key, out var v) ? v : null;

        public static ContentLine? Parse(string line)
        {
            bool quoted = false;
            int colon = -1;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"') quoted = !quoted;
                else if (c == ':' && !quoted) { colon = i; break; }
            }
            if (colon <= 0) return null;
            var head = line[..colon];
            var parts = new List<string>();
            quoted = false;
            int last = 0;
            for (int i = 0; i < head.Length; i++)
            {
                if (head[i] == '"') quoted = !quoted;
                else if (head[i] == ';' && !quoted) { parts.Add(head[last..i]); last = i + 1; }
            }
            parts.Add(head[last..]);
            var name = parts[0].Trim().ToUpperInvariant();
            if (name.Length == 0) return null;
            var ps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in parts.Skip(1))
            {
                int eq = p.IndexOf('=');
                if (eq <= 0) continue;
                ps[p[..eq].Trim()] = p[(eq + 1)..].Trim().Trim('"');
            }
            return new ContentLine(name, ps, line[(colon + 1)..]);
        }
    }

    private sealed class VEvent
    {
        private string? _uid;
        public string Uid => _uid ??= $"{Title}@{Start?.Wall:O}";
        public string Title { get; private set; } = "(No title)";
        public string? Location { get; private set; }
        public string? Description { get; private set; }
        public IcsTime? Start { get; private set; }
        public IcsTime? End { get; private set; }
        public TimeSpan? Duration { get; private set; }
        public bool Cancelled { get; private set; }
        public string? RRule { get; private set; }
        public IcsTime? RecurrenceId { get; private set; }
        public List<IcsTime> ExDates { get; } = [];
        public List<IcsTime> RDates { get; } = [];

        public void Apply(ContentLine cl, TimeZoneInfo local)
        {
            switch (cl.Name)
            {
                case "UID": _uid = cl.Value.Trim(); break;
                case "SUMMARY": { var s = IcsParser.Unescape(cl.Value).Trim(); if (s.Length > 0) Title = s; break; }
                case "LOCATION": { var s = IcsParser.Unescape(cl.Value).Trim(); Location = s.Length > 0 ? s : null; break; }
                case "DESCRIPTION": Description = IcsParser.Unescape(cl.Value); break;
                case "STATUS": Cancelled = cl.Value.Trim().Equals("CANCELLED", StringComparison.OrdinalIgnoreCase); break;
                case "DTSTART": Start = Time(cl) ?? throw new FormatException("DTSTART"); break;
                case "DTEND": End = Time(cl); break;
                case "DURATION": Duration = ParseDuration(cl.Value); break;
                case "RRULE": RRule = cl.Value.Trim(); break;
                case "RECURRENCE-ID": RecurrenceId = Time(cl); break;
                case "EXDATE": ExDates.AddRange(Times(cl)); break;
                case "RDATE": RDates.AddRange(Times(cl)); break;
            }
        }

        private static IcsTime? Time(ContentLine cl) => Times(cl).Select(t => (IcsTime?)t).FirstOrDefault();

        private static IEnumerable<IcsTime> Times(ContentLine cl)
        {
            var tz = cl.Param("TZID");
            foreach (var part in cl.Value.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var v = part.Split('/')[0]; // PERIOD values: take the start
                if (IcsTime.TryParse(v, tz, out var t)) yield return t;
            }
        }
    }

    /// <summary>Parses an RFC 5545 duration like "PT1H30M", "P1D" or "-P1W".</summary>
    internal static TimeSpan? ParseDuration(string s)
    {
        s = s.Trim().ToUpperInvariant();
        if (s.Length == 0) return null;
        int sign = 1, i = 0;
        if (s[0] == '+' || s[0] == '-') { sign = s[0] == '-' ? -1 : 1; i++; }
        if (i >= s.Length || s[i] != 'P') return null;
        i++;
        var total = TimeSpan.Zero;
        bool any = false;
        while (i < s.Length)
        {
            if (s[i] == 'T') { i++; continue; }
            int startNum = i;
            while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
            if (i == startNum || i >= s.Length) return null;
            if (!int.TryParse(s.AsSpan(startNum, i - startNum), NumberStyles.None, CultureInfo.InvariantCulture, out int n)) return null;
            TimeSpan? part = s[i] switch
            {
                'W' => TimeSpan.FromDays(7.0 * n),
                'D' => TimeSpan.FromDays(n),
                'H' => TimeSpan.FromHours(n),
                'M' => TimeSpan.FromMinutes(n),
                'S' => TimeSpan.FromSeconds(n),
                _ => null,
            };
            if (part is null) return null;
            total += part.Value;
            any = true;
            i++;
        }
        return any ? sign * total : null;
    }

    internal enum Freq { Daily, Weekly, Monthly, Yearly }

    internal sealed class RRule
    {
        public Freq Freq { get; private init; }
        public int Interval { get; private init; } = 1;
        public int? Count { get; private init; }
        public IcsTime? Until { get; private init; }
        public List<(int N, DayOfWeek Day)> ByDay { get; } = [];
        public List<int> ByMonthDay { get; } = [];
        public List<int> ByMonth { get; } = [];
        public List<int> BySetPos { get; } = [];
        public DayOfWeek WeekStart { get; private init; } = DayOfWeek.Monday;

        /// <summary>Null for unsupported (e.g. HOURLY) or malformed rules.</summary>
        public static RRule? Parse(string text)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                if (eq > 0) map[part[..eq].Trim()] = part[(eq + 1)..].Trim();
            }
            if (!map.TryGetValue("FREQ", out var f)) return null;
            Freq freq;
            switch (f.ToUpperInvariant())
            {
                case "DAILY": freq = Freq.Daily; break;
                case "WEEKLY": freq = Freq.Weekly; break;
                case "MONTHLY": freq = Freq.Monthly; break;
                case "YEARLY": freq = Freq.Yearly; break;
                default: return null;
            }
            IcsTime? until = null;
            if (map.TryGetValue("UNTIL", out var u) && IcsTime.TryParse(u, null, out var ut)) until = ut;
            int? count = map.TryGetValue("COUNT", out var c) && int.TryParse(c, out var ci) && ci > 0 ? ci : null;
            int interval = map.TryGetValue("INTERVAL", out var iv) && int.TryParse(iv, out var ii) && ii > 0 ? ii : 1;
            var rule = new RRule
            {
                Freq = freq, Interval = interval, Count = count, Until = until,
                WeekStart = map.TryGetValue("WKST", out var w) && Day(w) is { } wd ? wd : DayOfWeek.Monday,
            };
            if (map.TryGetValue("BYDAY", out var bd))
                foreach (var item in bd.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var s = item.Trim();
                    if (s.Length < 2) return null;
                    if (Day(s[^2..]) is not { } day) return null;
                    int n = 0;
                    if (s.Length > 2 && !int.TryParse(s[..^2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n)) return null;
                    rule.ByDay.Add((n, day));
                }
            Ints(map, "BYMONTHDAY", rule.ByMonthDay, d => d != 0 && Math.Abs(d) <= 31);
            Ints(map, "BYMONTH", rule.ByMonth, m => m is >= 1 and <= 12);
            Ints(map, "BYSETPOS", rule.BySetPos, p => p != 0 && Math.Abs(p) <= 366);
            return rule;
        }

        private static void Ints(Dictionary<string, string> map, string key, List<int> into, Func<int, bool> valid)
        {
            if (!map.TryGetValue(key, out var v)) return;
            foreach (var p in v.Split(',', StringSplitOptions.RemoveEmptyEntries))
                if (int.TryParse(p.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) && valid(n)) into.Add(n);
        }

        private static DayOfWeek? Day(string s) => s.Trim().ToUpperInvariant() switch
        {
            "SU" => DayOfWeek.Sunday, "MO" => DayOfWeek.Monday, "TU" => DayOfWeek.Tuesday, "WE" => DayOfWeek.Wednesday,
            "TH" => DayOfWeek.Thursday, "FR" => DayOfWeek.Friday, "SA" => DayOfWeek.Saturday, _ => null,
        };

        /// <summary>Occurrence start times in the event's wall clock, starting with DTSTART, in order.</summary>
        public IEnumerable<DateTime> Walls(DateTime start, Func<DateTime, bool> pastUntil, DateTime stopWall)
        {
            if (pastUntil(start)) yield break;
            yield return start;
            int emitted = 1;
            var tod = start.TimeOfDay;
            for (int k = 0; k < MaxPeriods; k++)
            {
                if (Count is int max && emitted >= max) yield break;
                var (periodStart, days) = Period(start, k);
                if (periodStart > stopWall || periodStart.Year > 9000) yield break;
                foreach (var d in days)
                {
                    var c = d + tod;
                    if (c <= start) continue;
                    if (pastUntil(c)) yield break;
                    yield return c;
                    if (Count is int m && ++emitted >= m) yield break;
                }
            }
        }

        private (DateTime PeriodStart, List<DateTime> Days) Period(DateTime start, int k)
        {
            var d0 = start.Date;
            List<DateTime> days;
            DateTime ps;
            switch (Freq)
            {
                case Freq.Daily:
                    ps = d0.AddDays((double)k * Interval);
                    days = [];
                    if ((ByMonth.Count == 0 || ByMonth.Contains(ps.Month)) &&
                        (ByMonthDay.Count == 0 || ByMonthDay.Any(md => ResolveMonthDay(ps.Year, ps.Month, md) == ps.Day)) &&
                        (ByDay.Count == 0 || ByDay.Any(b => b.Day == ps.DayOfWeek)))
                        days.Add(ps);
                    break;
                case Freq.Weekly:
                    var weekStart = d0.AddDays(-((7 + (int)d0.DayOfWeek - (int)WeekStart) % 7));
                    ps = weekStart.AddDays(7.0 * Interval * k);
                    IEnumerable<DayOfWeek> wds = ByDay.Count > 0 ? ByDay.Select(b => b.Day).Distinct() : [start.DayOfWeek];
                    days = wds.Select(wd => ps.AddDays((7 + (int)wd - (int)WeekStart) % 7))
                        .Where(d => ByMonth.Count == 0 || ByMonth.Contains(d.Month)).ToList();
                    break;
                case Freq.Monthly:
                    ps = new DateTime(d0.Year, d0.Month, 1).AddMonths(k * Interval);
                    days = ByMonth.Count > 0 && !ByMonth.Contains(ps.Month) ? [] : MonthDays(ps.Year, ps.Month, start.Day);
                    break;
                default:
                    ps = new DateTime(d0.Year + k * Interval, 1, 1);
                    days = [];
                    if (ByMonth.Count == 0 && ByDay.Any(b => b.N != 0) && ByMonthDay.Count == 0)
                    {
                        foreach (var (n, wd) in ByDay)
                            days.AddRange(NthInRange(ps, ps.AddYears(1), n, wd));
                    }
                    else
                    {
                        IEnumerable<int> months = ByMonth.Count > 0 ? ByMonth
                            : ByDay.Count > 0 || ByMonthDay.Count > 0 ? Enumerable.Range(1, 12) : [start.Month];
                        foreach (var m in months) days.AddRange(MonthDays(ps.Year, m, start.Day));
                    }
                    break;
            }
            days = days.Distinct().Order().ToList();
            if (BySetPos.Count > 0 && days.Count > 0)
                days = BySetPos.Select(p => p > 0 ? p - 1 : days.Count + p).Where(i => i >= 0 && i < days.Count)
                    .Select(i => days[i]).Distinct().Order().ToList();
            return (ps, days);
        }

        private List<DateTime> MonthDays(int year, int month, int defaultDay)
        {
            var first = new DateTime(year, month, 1);
            int dim = DateTime.DaysInMonth(year, month);
            var list = new List<DateTime>();
            if (ByDay.Count > 0)
            {
                foreach (var (n, wd) in ByDay) list.AddRange(NthInRange(first, first.AddMonths(1), n, wd));
                if (ByMonthDay.Count > 0)
                    list = list.Where(d => ByMonthDay.Any(md => ResolveMonthDay(year, month, md) == d.Day)).ToList();
            }
            else if (ByMonthDay.Count > 0)
            {
                foreach (var md in ByMonthDay)
                    if (ResolveMonthDay(year, month, md) is int day) list.Add(new DateTime(year, month, day));
            }
            else if (defaultDay <= dim) list.Add(new DateTime(year, month, defaultDay));
            return list;
        }

        private static int? ResolveMonthDay(int year, int month, int md)
        {
            int dim = DateTime.DaysInMonth(year, month);
            int day = md > 0 ? md : dim + md + 1;
            return day >= 1 && day <= dim ? day : null;
        }

        /// <summary>The nth (1-based; negative counts from the end; 0 = every) weekday in [from, to).</summary>
        private static IEnumerable<DateTime> NthInRange(DateTime from, DateTime to, int n, DayOfWeek wd)
        {
            var firstMatch = from.AddDays((7 + (int)wd - (int)from.DayOfWeek) % 7);
            if (n == 0)
            {
                for (var d = firstMatch; d < to; d = d.AddDays(7)) yield return d;
            }
            else if (n > 0)
            {
                var d = firstMatch.AddDays(7.0 * (n - 1));
                if (d < to) yield return d;
            }
            else
            {
                var lastDay = to.AddDays(-1);
                var lastMatch = lastDay.AddDays(-((7 + (int)lastDay.DayOfWeek - (int)wd) % 7));
                var d = lastMatch.AddDays(7.0 * (n + 1));
                if (d >= from) yield return d;
            }
        }
    }
}
