// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Kitbar.App.Services;
using Kitbar.Core.Calendar;

namespace Kitbar.App.Features.Island.Calendar;

/// <summary>The island's Calendar tab: a month grid on the left, upcoming events (or a picked day) on the right.</summary>
internal sealed class CalendarSectionView : Border
{
    private const double CellWidth = 29, CellHeight = 25;

    private readonly IslandCalendarModule _module;
    private readonly TextBlock _monthTitle = IslandStyle.Label("", 13, bold: true);
    private readonly UniformGrid _days = new() { Columns = 7, Rows = 6 };
    private readonly TextBlock _listTitle = IslandStyle.Label("Upcoming", 13, bold: true);
    private readonly TextBlock _back = IslandStyle.Label("Upcoming ›", 11, color: IslandStyle.Accent);
    private readonly StackPanel _list = new();
    private readonly ScrollViewer _scroll;
    private readonly DayOfWeek _firstDay = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;

    private DateTime _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private DateTime? _selected;
    private (DateTime Month, int Version) _cacheKey;
    private ILookup<DateTime, CalendarOccurrence>? _monthEvents;

    public CalendarSectionView(IslandCalendarModule module)
    {
        _module = module;
        Background = Brushes.Transparent;
        Padding = new Thickness(4, 2, 4, 2);
        MinHeight = 210;

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(CellWidth * 7) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left: month grid.
        var header = new DockPanel { Height = 24, LastChildFill = true };
        var prev = NavButton("‹", () => ShowMonth(_month.AddMonths(-1)));
        var next = NavButton("›", () => ShowMonth(_month.AddMonths(1)));
        DockPanel.SetDock(prev, Dock.Left);
        DockPanel.SetDock(next, Dock.Right);
        header.Children.Add(prev);
        header.Children.Add(next);
        _monthTitle.HorizontalAlignment = HorizontalAlignment.Center;
        _monthTitle.VerticalAlignment = VerticalAlignment.Center;
        _monthTitle.Cursor = Cursors.Hand;
        _monthTitle.ToolTip = "Back to today";
        _monthTitle.MouseLeftButtonUp += (_, _) => { _selected = null; ShowMonth(new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)); };
        header.Children.Add(_monthTitle);

        var weekdays = new UniformGrid { Columns = 7, Height = 16 };
        var names = CultureInfo.CurrentCulture.DateTimeFormat.ShortestDayNames;
        for (int i = 0; i < 7; i++)
        {
            var label = IslandStyle.Label(names[((int)_firstDay + i) % 7], 10, color: IslandStyle.Muted);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            weekdays.Children.Add(label);
        }
        _days.Height = CellHeight * 6;

        var left = new StackPanel();
        left.Children.Add(header);
        left.Children.Add(weekdays);
        left.Children.Add(_days);
        root.Children.Add(left);

        // Right: list.
        var listHeader = new DockPanel { Height = 24 };
        _back.VerticalAlignment = VerticalAlignment.Center;
        _back.Cursor = Cursors.Hand;
        _back.MouseLeftButtonUp += (_, _) => { _selected = null; Render(); };
        DockPanel.SetDock(_back, Dock.Right);
        listHeader.Children.Add(_back);
        _listTitle.VerticalAlignment = VerticalAlignment.Center;
        listHeader.Children.Add(_listTitle);

        _scroll = new ScrollViewer
        {
            Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Height = 186, Focusable = false,
        };
        var right = new DockPanel();
        DockPanel.SetDock(listHeader, Dock.Top);
        right.Children.Add(listHeader);
        right.Children.Add(_scroll);
        Grid.SetColumn(right, 2);
        root.Children.Add(right);

        Child = root;
    }

    private static Button NavButton(string glyph, Action onClick)
    {
        var b = IslandStyle.Button(glyph, onClick, 14);
        b.Background = Brushes.Transparent;
        b.Padding = new Thickness(8, 0, 8, 2);
        b.Margin = new Thickness(0);
        return b;
    }

    private void ShowMonth(DateTime month)
    {
        _month = new DateTime(month.Year, month.Month, 1);
        _selected = null;
        Render();
    }

    /// <summary>Redraws everything (called on open and whenever calendar data changes).</summary>
    public void Render()
    {
        try
        {
            RenderMonth();
            RenderList();
        }
        catch (Exception ex) { Log.Error("Calendar section failed to draw", ex); }
    }

    private ILookup<DateTime, CalendarOccurrence> MonthEvents(IReadOnlyList<DateTime> grid)
    {
        var key = (_month, _module.Version);
        if (_monthEvents is null || _cacheKey != key)
        {
            var from = grid[0];
            var to = grid[^1].AddDays(1);
            var days = new List<(DateTime Day, CalendarOccurrence Occ)>();
            foreach (var o in _module.Range(from, to))
            {
                // An event appears on every day it covers (its end is exclusive).
                var first = o.Event.Start.Date < from ? from : o.Event.Start.Date;
                var lastMoment = o.Event.End > o.Event.Start ? o.Event.End.AddTicks(-1) : o.Event.Start;
                var last = lastMoment.Date >= to ? to.AddDays(-1) : lastMoment.Date;
                for (var d = first; d <= last; d = d.AddDays(1)) days.Add((d, o));
            }
            _monthEvents = days.ToLookup(x => x.Day, x => x.Occ);
            _cacheKey = key;
        }
        return _monthEvents;
    }

    private void RenderMonth()
    {
        _monthTitle.Text = _month.ToString("MMMM yyyy", CultureInfo.CurrentCulture);
        var grid = CalendarAgenda.MonthGrid(_month.Year, _month.Month, _firstDay);
        var events = MonthEvents(grid);
        var today = DateTime.Today;
        _days.Children.Clear();
        foreach (var day in grid)
        {
            bool inMonth = day.Month == _month.Month;
            bool isToday = day == today;
            bool isSelected = _selected == day;

            var number = IslandStyle.Label(day.Day.ToString(CultureInfo.CurrentCulture), 11, bold: isToday,
                color: isToday ? Brushes.White : inMonth ? IslandStyle.Text : IslandStyle.Muted);
            number.HorizontalAlignment = HorizontalAlignment.Center;
            number.VerticalAlignment = VerticalAlignment.Center;
            var circle = new Border
            {
                Width = 20, Height = 18, CornerRadius = new CornerRadius(9), Child = number,
                Background = isToday ? IslandStyle.Accent : isSelected ? IslandStyle.Card : Brushes.Transparent,
                BorderBrush = isSelected && isToday ? Brushes.White : null,
                BorderThickness = new Thickness(isSelected && isToday ? 1 : 0),
                HorizontalAlignment = HorizontalAlignment.Center,
            };

            var dots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Height = 4, Margin = new Thickness(0, 2, 0, 0) };
            foreach (var color in events[day].Select(o => o.Color).Distinct().Take(3))
                dots.Children.Add(new Ellipse { Width = 4, Height = 4, Fill = color, Margin = new Thickness(1, 0, 1, 0) });

            var cell = new StackPanel { Background = Brushes.Transparent, Cursor = Cursors.Hand, Opacity = inMonth ? 1 : 0.55 };
            cell.Children.Add(circle);
            cell.Children.Add(dots);
            var picked = day;
            cell.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                _selected = _selected == picked ? null : picked;
                if (picked.Month != _month.Month || picked.Year != _month.Year) _month = new DateTime(picked.Year, picked.Month, 1);
                Render();
            };
            _days.Children.Add(cell);
        }
    }

    private void RenderList()
    {
        _list.Children.Clear();
        _back.Visibility = _selected is null ? Visibility.Collapsed : Visibility.Visible;

        if (!_module.HasSources)
        {
            _listTitle.Text = "Calendar";
            AddNote("No calendars yet.");
            AddNote("Add a secret iCal link from Google Calendar, Outlook.com or iCloud in Kitbar settings → Calendar.");
            return;
        }

        if (_selected is { } day)
        {
            _listTitle.Text = DayName(day, long_: true);
            var items = MonthEvents(CalendarAgenda.MonthGrid(_month.Year, _month.Month, _firstDay))[day].ToList();
            if (items.Count == 0) { AddNote("Nothing on this day."); return; }
            foreach (var o in items) AddRow(o, day);
        }
        else
        {
            _listTitle.Text = "Upcoming";
            var items = _module.Upcoming(7);
            if (items.Count == 0)
            {
                if (_module.LoadError() is { } error) AddNote("⚠ " + error);
                else AddNote(_module.IsRefreshing ? "Loading…" : "Nothing in the next 7 days.");
                return;
            }
            DateTime? lastDay = null;
            var today = DateTime.Today;
            foreach (var o in items.Take(40))
            {
                var d = o.Event.Start.Date < today ? today : o.Event.Start.Date;
                if (lastDay != d)
                {
                    var h = IslandStyle.Label(DayName(d, long_: false), 11, bold: true, color: IslandStyle.Muted);
                    h.Margin = new Thickness(0, lastDay is null ? 0 : 6, 0, 2);
                    _list.Children.Add(h);
                    lastDay = d;
                }
                AddRow(o, d);
            }
        }
        _scroll.ScrollToTop();
    }

    private void AddNote(string text)
    {
        var t = IslandStyle.Label(text, 12, color: IslandStyle.Muted);
        t.TextWrapping = TextWrapping.Wrap;
        t.Margin = new Thickness(0, 0, 0, 6);
        _list.Children.Add(t);
    }

    private void AddRow(CalendarOccurrence o, DateTime day)
    {
        var e = o.Event;
        var g = new Grid { Margin = new Thickness(0, 1, 0, 4), ToolTip = Tooltip(o) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var dot = new Ellipse { Width = 7, Height = 7, Fill = o.Color, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0) };
        g.Children.Add(dot);

        var now = DateTime.Now;
        bool ongoing = !e.AllDay && e.Start <= now && e.End > now;
        string time = e.AllDay ? "All day"
            : e.Start.Date < day ? "…" + e.End.ToString("t", CultureInfo.CurrentCulture)
            : e.Start.ToString("t", CultureInfo.CurrentCulture);
        var timeLabel = IslandStyle.Label(ongoing ? "Now" : time, 11, color: ongoing ? IslandStyle.Good : IslandStyle.Muted);
        timeLabel.Margin = new Thickness(0, 1, 4, 0);
        Grid.SetColumn(timeLabel, 1);
        g.Children.Add(timeLabel);

        var text = new StackPanel();
        text.Children.Add(IslandStyle.Label(e.Title, 12, bold: true));
        if (!string.IsNullOrWhiteSpace(e.Location))
            text.Children.Add(IslandStyle.Label(e.Location.Replace('\n', ' '), 11, color: IslandStyle.Muted));
        Grid.SetColumn(text, 2);
        g.Children.Add(text);
        _list.Children.Add(g);
    }

    private static string Tooltip(CalendarOccurrence o)
    {
        var e = o.Event;
        var c = CultureInfo.CurrentCulture;
        string when = e.AllDay
            ? (e.End - e.Start).TotalDays > 1 ? $"{e.Start.ToString("d", c)} – {e.End.AddDays(-1).ToString("d", c)}" : e.Start.ToString("D", c)
            : e.End.Date == e.Start.Date || e.End <= e.Start
                ? $"{e.Start.ToString("D", c)}, {e.Start.ToString("t", c)}{(e.End > e.Start ? " – " + e.End.ToString("t", c) : "")}"
                : $"{e.Start.ToString("g", c)} – {e.End.ToString("g", c)}";
        var lines = new List<string> { e.Title, when };
        if (!string.IsNullOrWhiteSpace(e.Location)) lines.Add(e.Location);
        lines.Add(o.SourceName);
        return string.Join("\n", lines);
    }

    private static string DayName(DateTime day, bool long_)
    {
        var today = DateTime.Today;
        var c = CultureInfo.CurrentCulture;
        if (day == today) return long_ ? "Today · " + day.ToString("ddd d MMM", c) : "Today";
        if (day == today.AddDays(1)) return long_ ? "Tomorrow · " + day.ToString("ddd d MMM", c) : "Tomorrow";
        return day.ToString(long_ ? "dddd d MMM" : "ddd d MMM", c);
    }
}
