// SPDX-License-Identifier: GPL-3.0-or-later
using Kitbar.Core.Calendar;

namespace Kitbar.Tests;

public class CalendarTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static string Cal(params string[][] events) =>
        string.Join("\r\n", new[] { "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//test//EN" }
            .Concat(events.SelectMany(e => e)).Append("END:VCALENDAR"));

    private static string[] Event(params string[] props) =>
        new[] { "BEGIN:VEVENT" }.Concat(props).Append("END:VEVENT").ToArray();

    private static IReadOnlyList<CalendarEvent> Expand(string ics, DateTime from, DateTime to, TimeZoneInfo? local = null) =>
        IcsParser.Expand(ics, from, to, local ?? Utc);

    private static readonly DateTime Y2026 = new(2026, 1, 1);
    private static readonly DateTime Y2027 = new(2027, 1, 1);

    [Fact]
    public void Utc_time_is_converted_to_local()
    {
        var ics = Cal(Event("UID:a", "SUMMARY:Lunch", "LOCATION:Cafe", "DTSTART:20260115T120000Z", "DTEND:20260115T130000Z"));
        var e = Assert.Single(Expand(ics, Y2026, Y2027, Berlin));
        Assert.Equal("a", e.Uid);
        Assert.Equal("Lunch", e.Title);
        Assert.Equal("Cafe", e.Location);
        Assert.Equal(new DateTime(2026, 1, 15, 13, 0, 0), e.Start);
        Assert.Equal(new DateTime(2026, 1, 15, 14, 0, 0), e.End);
        Assert.False(e.AllDay);
    }

    [Fact]
    public void All_day_events_keep_their_dates()
    {
        var ics = Cal(
            Event("UID:a", "SUMMARY:Holiday", "DTSTART;VALUE=DATE:20261205", "DTEND;VALUE=DATE:20261206"),
            Event("UID:b", "SUMMARY:Trip", "DTSTART;VALUE=DATE:20261210", "DTEND;VALUE=DATE:20261213"),
            Event("UID:c", "SUMMARY:No end", "DTSTART;VALUE=DATE:20261220"));
        var list = Expand(ics, new DateTime(2026, 12, 1), new DateTime(2027, 1, 1), Berlin);
        Assert.Equal(3, list.Count);
        Assert.All(list, e => Assert.True(e.AllDay));
        Assert.Equal((new DateTime(2026, 12, 5), new DateTime(2026, 12, 6)), (list[0].Start, list[0].End));
        Assert.Equal((new DateTime(2026, 12, 10), new DateTime(2026, 12, 13)), (list[1].Start, list[1].End));
        Assert.Equal((new DateTime(2026, 12, 20), new DateTime(2026, 12, 21)), (list[2].Start, list[2].End));
    }

    [Fact]
    public void Tzid_iana_and_windows_ids_are_resolved()
    {
        var ics = Cal(
            Event("UID:ny", "SUMMARY:NY", "DTSTART;TZID=America/New_York:20260115T090000", "DTEND;TZID=America/New_York:20260115T100000"),
            Event("UID:pt", "SUMMARY:PT", "DTSTART;TZID=\"Pacific Standard Time\":20260715T090000", "DURATION:PT30M"),
            Event("UID:moz", "SUMMARY:Moz", "DTSTART;TZID=/mozilla.org/20050126_1/Europe/Berlin:20260201T100000"));
        var list = Expand(ics, Y2026, Y2027);
        Assert.Equal(new DateTime(2026, 1, 15, 14, 0, 0), list.Single(e => e.Uid == "ny").Start);
        Assert.Equal(new DateTime(2026, 1, 15, 15, 0, 0), list.Single(e => e.Uid == "ny").End);
        var pt = list.Single(e => e.Uid == "pt");
        Assert.Equal(new DateTime(2026, 7, 15, 16, 0, 0), pt.Start);
        Assert.Equal(TimeSpan.FromMinutes(30), pt.End - pt.Start);
        Assert.Equal(new DateTime(2026, 2, 1, 9, 0, 0), list.Single(e => e.Uid == "moz").Start);
    }

    [Fact]
    public void Unknown_tzid_and_floating_times_are_local()
    {
        var ics = Cal(
            Event("UID:a", "SUMMARY:A", "DTSTART;TZID=Mars/Olympus_Mons:20260301T080000"),
            Event("UID:b", "SUMMARY:B", "DTSTART:20260301T090000"));
        var list = Expand(ics, Y2026, Y2027, Berlin);
        Assert.Equal(new DateTime(2026, 3, 1, 8, 0, 0), list[0].Start);
        Assert.Equal(new DateTime(2026, 3, 1, 9, 0, 0), list[1].Start);
    }

    [Fact]
    public void Weekly_byday_with_count()
    {
        // 2 Nov 2026 is a Monday.
        var ics = Cal(Event("UID:w", "SUMMARY:Gym", "DTSTART:20261102T070000Z", "DTEND:20261102T080000Z",
            "RRULE:FREQ=WEEKLY;BYDAY=MO,WE,FR;COUNT=5"));
        var starts = Expand(ics, Y2026, Y2027).Select(e => e.Start.Day).ToArray();
        Assert.Equal([2, 4, 6, 9, 11], starts);
    }

    [Fact]
    public void Weekly_interval_with_until()
    {
        var ics = Cal(Event("UID:w", "SUMMARY:Sync", "DTSTART:20260105T100000Z", "DURATION:PT1H",
            "RRULE:FREQ=WEEKLY;INTERVAL=2;UNTIL=20260216T100000Z"));
        var starts = Expand(ics, Y2026, Y2027).Select(e => e.Start.Date).ToArray();
        Assert.Equal([new DateTime(2026, 1, 5), new DateTime(2026, 1, 19), new DateTime(2026, 2, 2), new DateTime(2026, 2, 16)], starts);
    }

    [Fact]
    public void Monthly_last_friday_and_second_tuesday()
    {
        var ics = Cal(
            Event("UID:f", "SUMMARY:Last Friday", "DTSTART:20260130T160000Z", "RRULE:FREQ=MONTHLY;BYDAY=-1FR;COUNT=3"),
            Event("UID:t", "SUMMARY:Second Tuesday", "DTSTART:20260113T160000Z", "RRULE:FREQ=MONTHLY;BYDAY=2TU;COUNT=2"));
        var list = Expand(ics, Y2026, Y2027);
        Assert.Equal([new DateTime(2026, 1, 30), new DateTime(2026, 2, 27), new DateTime(2026, 3, 27)],
            list.Where(e => e.Uid == "f").Select(e => e.Start.Date).ToArray());
        Assert.Equal([new DateTime(2026, 1, 13), new DateTime(2026, 2, 10)],
            list.Where(e => e.Uid == "t").Select(e => e.Start.Date).ToArray());
    }

    [Fact]
    public void Monthly_by_month_day_skips_short_months()
    {
        var ics = Cal(Event("UID:m", "SUMMARY:Rent", "DTSTART;VALUE=DATE:20260131", "RRULE:FREQ=MONTHLY;COUNT=3"));
        var starts = Expand(ics, Y2026, Y2027).Select(e => e.Start).ToArray();
        Assert.Equal([new DateTime(2026, 1, 31), new DateTime(2026, 3, 31), new DateTime(2026, 5, 31)], starts);
    }

    [Fact]
    public void Monthly_last_weekday_with_bysetpos()
    {
        var ics = Cal(Event("UID:m", "SUMMARY:Report", "DTSTART:20260130T090000Z",
            "RRULE:FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1;COUNT=3"));
        var starts = Expand(ics, Y2026, Y2027).Select(e => e.Start.Date).ToArray();
        Assert.Equal([new DateTime(2026, 1, 30), new DateTime(2026, 2, 27), new DateTime(2026, 3, 31)], starts);
    }

    [Fact]
    public void Yearly_all_day_birthday_and_daily_interval()
    {
        var ics = Cal(
            Event("UID:b", "SUMMARY:Birthday", "DTSTART;VALUE=DATE:20200310", "RRULE:FREQ=YEARLY"),
            Event("UID:d", "SUMMARY:Pills", "DTSTART:20260301T080000Z", "RRULE:FREQ=DAILY;INTERVAL=2;COUNT=3"));
        var list = Expand(ics, new DateTime(2026, 1, 1), new DateTime(2028, 1, 1));
        Assert.Equal([new DateTime(2026, 3, 10), new DateTime(2027, 3, 10)], list.Where(e => e.Uid == "b").Select(e => e.Start).ToArray());
        Assert.Equal([1, 3, 5], list.Where(e => e.Uid == "d").Select(e => e.Start.Day).ToArray());
    }

    [Fact]
    public void Exdate_removes_occurrences()
    {
        var ics = Cal(Event("UID:d", "SUMMARY:Daily", "DTSTART;TZID=Europe/Berlin:20260302T090000",
            "RRULE:FREQ=DAILY;COUNT=5", "EXDATE;TZID=Europe/Berlin:20260304T090000,20260305T090000"));
        var days = Expand(ics, Y2026, Y2027, Berlin).Select(e => e.Start.Day).ToArray();
        Assert.Equal([2, 3, 6], days);
    }

    [Fact]
    public void Recurrence_id_overrides_and_cancels_instances()
    {
        var ics = Cal(
            Event("UID:s", "SUMMARY:Standup", "DTSTART:20261102T090000Z", "DTEND:20261102T091500Z", "RRULE:FREQ=WEEKLY;COUNT=4"),
            Event("UID:s", "RECURRENCE-ID:20261109T090000Z", "SUMMARY:Standup (moved)", "DTSTART:20261110T130000Z", "DTEND:20261110T131500Z"),
            Event("UID:s", "RECURRENCE-ID:20261116T090000Z", "STATUS:CANCELLED", "DTSTART:20261116T090000Z"));
        var list = Expand(ics, Y2026, Y2027);
        Assert.Equal(3, list.Count);
        Assert.Equal(new DateTime(2026, 11, 2, 9, 0, 0), list[0].Start);
        Assert.Equal(("Standup (moved)", new DateTime(2026, 11, 10, 13, 0, 0)), (list[1].Title, list[1].Start));
        Assert.Equal(new DateTime(2026, 11, 23, 9, 0, 0), list[2].Start);
    }

    [Fact]
    public void Recurrence_follows_the_events_zone_across_dst()
    {
        // 09:00 Berlin is 08:00 UTC in winter and 07:00 UTC in summer.
        var ics = Cal(Event("UID:w", "SUMMARY:Weekly", "DTSTART;TZID=Europe/Berlin:20260323T090000", "RRULE:FREQ=WEEKLY;COUNT=2"));
        var list = Expand(ics, Y2026, Y2027);
        Assert.Equal(new DateTime(2026, 3, 23, 8, 0, 0), list[0].Start);
        Assert.Equal(new DateTime(2026, 3, 30, 7, 0, 0), list[1].Start);
    }

    [Fact]
    public void Folded_lines_and_escapes_are_decoded()
    {
        var ics = "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:x\r\nSUMMARY:Planning\\, review \r\n and\\; retro\r\nDESCRIPTION:Line1\\nLine2\\\\end\r\n" +
                  "LOCATION;LANGUAGE=en:Room \"A\"\r\nDTSTART:20260601T100000Z\r\nBEGIN:VALARM\r\nSUMMARY:Alarm\r\nTRIGGER:-PT10M\r\nEND:VALARM\r\nEND:VEVENT\r\nEND:VCALENDAR";
        var e = Assert.Single(Expand(ics, Y2026, Y2027));
        Assert.Equal("Planning, review and; retro", e.Title);
        Assert.Equal("Line1\nLine2\\end", e.Description);
        Assert.Equal("Room \"A\"", e.Location);
    }

    [Fact]
    public void Unix_line_endings_and_tab_folding_work()
    {
        var ics = "BEGIN:VCALENDAR\nBEGIN:VEVENT\nSUMMARY:Long\n\ttitle\nDTSTART:20260601T100000Z\nEND:VEVENT\nEND:VCALENDAR\n";
        Assert.Equal("Longtitle", Assert.Single(Expand(ics, Y2026, Y2027)).Title);
    }

    [Fact]
    public void Cancelled_events_are_skipped()
    {
        var ics = Cal(
            Event("UID:a", "SUMMARY:Gone", "STATUS:CANCELLED", "DTSTART:20260601T100000Z"),
            Event("UID:b", "SUMMARY:Kept", "STATUS:CONFIRMED", "DTSTART:20260601T110000Z"));
        Assert.Equal("Kept", Assert.Single(Expand(ics, Y2026, Y2027)).Title);
    }

    [Fact]
    public void Only_occurrences_overlapping_the_range_are_returned_sorted()
    {
        var ics = Cal(
            Event("UID:late", "SUMMARY:Late", "DTSTART:20260610T100000Z"),
            Event("UID:span", "SUMMARY:Spans", "DTSTART:20260531T230000Z", "DTEND:20260601T010000Z"),
            Event("UID:early", "SUMMARY:Early", "DTSTART:20260602T100000Z"),
            Event("UID:out", "SUMMARY:Out", "DTSTART:20260701T100000Z"),
            Event("UID:inf", "SUMMARY:Forever", "DTSTART:20100101T120000Z", "RRULE:FREQ=DAILY"));
        var list = Expand(ics, new DateTime(2026, 6, 1), new DateTime(2026, 6, 15));
        Assert.Equal(["Spans", "Early", "Late"], list.Where(e => e.Uid != "inf").Select(e => e.Title).ToArray());
        Assert.Equal(14, list.Count(e => e.Uid == "inf"));
        Assert.Equal(list.OrderBy(e => e.Start).Select(e => e.Start), list.Select(e => e.Start));
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello world")]
    [InlineData("BEGIN:VEVENT\nDTSTART:garbage\nEND:VEVENT")]
    [InlineData("BEGIN:VEVENT\nSUMMARY:no start\nEND:VEVENT")]
    [InlineData("BEGIN:VCALENDAR\nBEGIN:VEVENT\nDTSTART:20260101T100000Z\nRRULE:FREQ=WEEKLY;BYDAY=XX\nEND:VEVENT")]
    [InlineData(":::;;;\n\n BEGIN\nEND:VEVENT\nEND:")]
    public void Garbage_never_throws(string ics)
    {
        var list = Expand(ics, Y2026, Y2027);
        Assert.True(list.Count <= 1);
    }

    [Fact]
    public void Broken_events_do_not_hide_good_ones()
    {
        var ics = Cal(
            Event("UID:bad", "SUMMARY:Bad", "DTSTART:2026-13-45"),
            Event("UID:good", "SUMMARY:Good", "DTSTART:20260601T100000Z", "DURATION:PT1H"),
            Event("UID:rule", "SUMMARY:Odd rule", "DTSTART:20260602T100000Z", "RRULE:FREQ=SECONDLY"));
        var list = Expand(ics, Y2026, Y2027);
        Assert.Equal(["Good", "Odd rule"], list.Select(e => e.Title).ToArray());
    }

    [Fact]
    public void Pill_text_counts_down_then_says_now()
    {
        var e = new CalendarEvent("s", "Standup", null, null, new DateTime(2026, 12, 1, 10, 0, 0), new DateTime(2026, 12, 1, 10, 15, 0), false);
        Assert.Null(CalendarAgenda.PillText(e, new DateTime(2026, 12, 1, 9, 44, 0)));
        Assert.Equal("Standup in 15 min", CalendarAgenda.PillText(e, new DateTime(2026, 12, 1, 9, 45, 0)));
        Assert.Equal("Standup in 5 min", CalendarAgenda.PillText(e, new DateTime(2026, 12, 1, 9, 55, 0)));
        Assert.Equal("Standup in 1 min", CalendarAgenda.PillText(e, new DateTime(2026, 12, 1, 9, 59, 30)));
        Assert.Equal("Standup now", CalendarAgenda.PillText(e, new DateTime(2026, 12, 1, 10, 3, 0)));
        Assert.Null(CalendarAgenda.PillText(e, new DateTime(2026, 12, 1, 10, 5, 0)));
        var longOne = e with { Title = "Quarterly planning with the whole team" };
        var text = CalendarAgenda.PillText(longOne, new DateTime(2026, 12, 1, 9, 55, 0))!;
        Assert.True(text.Length <= 28, text);
        Assert.EndsWith("… in 5 min", text);
    }

    [Fact]
    public void Relevant_picks_the_closest_timed_event()
    {
        var now = new DateTime(2026, 12, 1, 9, 58, 0);
        var events = new[]
        {
            new CalendarEvent("a", "All day", null, null, new DateTime(2026, 12, 1), new DateTime(2026, 12, 2), true),
            new CalendarEvent("b", "Later", null, null, now.AddMinutes(10), now.AddMinutes(40), false),
            new CalendarEvent("c", "Soon", null, null, now.AddMinutes(2), now.AddMinutes(30), false),
        };
        Assert.Equal("c", CalendarAgenda.Relevant(events, now)?.Uid);
        Assert.Null(CalendarAgenda.Relevant(events.Take(1), now));
    }

    [Fact]
    public void Month_grid_starts_on_the_requested_weekday()
    {
        var grid = CalendarAgenda.MonthGrid(2026, 12, DayOfWeek.Monday);
        Assert.Equal(42, grid.Count);
        Assert.Equal(new DateTime(2026, 11, 30), grid[0]);
        Assert.Equal(new DateTime(2026, 12, 1), grid[1]);
        Assert.Equal(new DateTime(2026, 11, 29), CalendarAgenda.MonthGrid(2026, 12, DayOfWeek.Sunday)[0]);
    }
}
