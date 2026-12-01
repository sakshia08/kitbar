// SPDX-License-Identifier: GPL-3.0-or-later
namespace Kitbar.Core.Calendar;

/// <summary>One occurrence of a calendar event, in local time.</summary>
/// <param name="Uid">The event's UID (shared by all occurrences of a recurring event).</param>
/// <param name="Start">Local start; midnight for all-day events.</param>
/// <param name="End">Local end (exclusive); the next midnight for a one-day all-day event.</param>
public sealed record CalendarEvent(
    string Uid, string Title, string? Location, string? Description, DateTime Start, DateTime End, bool AllDay)
{
    /// <summary>True when the occurrence overlaps [from, to).</summary>
    public bool Overlaps(DateTime from, DateTime to) =>
        End > Start ? Start < to && End > from : Start >= from && Start < to;
}
