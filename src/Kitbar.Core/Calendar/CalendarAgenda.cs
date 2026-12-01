// SPDX-License-Identifier: GPL-3.0-or-later
namespace Kitbar.Core.Calendar;

/// <summary>Small pure helpers for showing occurrences (month grid layout, "starts soon" text).</summary>
public static class CalendarAgenda
{
    public static readonly TimeSpan SoonWindow = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan NowWindow = TimeSpan.FromMinutes(5);

    /// <summary>The 42 days (6 weeks) of a month grid whose rows start on <paramref name="firstDay"/>.</summary>
    public static IReadOnlyList<DateTime> MonthGrid(int year, int month, DayOfWeek firstDay)
    {
        var first = new DateTime(year, month, 1);
        var start = first.AddDays(-((7 + (int)first.DayOfWeek - (int)firstDay) % 7));
        return Enumerable.Range(0, 42).Select(i => start.AddDays(i)).ToList();
    }

    /// <summary>Timed occurrence that should show in the pill: starting within 15 minutes, or started under 5 minutes ago.</summary>
    public static CalendarEvent? Relevant(IEnumerable<CalendarEvent> events, DateTime now) =>
        events.Where(e => !e.AllDay && IsRelevant(e, now))
            .OrderBy(e => (e.Start - now).Duration())
            .FirstOrDefault();

    public static bool IsRelevant(CalendarEvent e, DateTime now)
    {
        var until = e.Start - now;
        return until > TimeSpan.Zero ? until <= SoonWindow : -until < NowWindow;
    }

    /// <summary>"Standup in 5 min" / "Standup now", shortened to <paramref name="maxLength"/>; null when not relevant.</summary>
    public static string? PillText(CalendarEvent e, DateTime now, int maxLength = 28)
    {
        if (e.AllDay || !IsRelevant(e, now)) return null;
        var until = e.Start - now;
        string suffix = until > TimeSpan.Zero ? $"in {Math.Max(1, (int)Math.Ceiling(until.TotalMinutes))} min" : "now";
        return $"{Shorten(e.Title, Math.Max(4, maxLength - suffix.Length - 1))} {suffix}";
    }

    public static string Shorten(string text, int max) =>
        text.Length <= max ? text : text[..Math.Max(1, max - 1)].TrimEnd() + "…";
}
