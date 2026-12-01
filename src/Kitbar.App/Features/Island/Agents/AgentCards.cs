// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using Kitbar.Core.Agents;

namespace Kitbar.App.Features.Island.Agents;

/// <summary>Builds the island section: one dark card per agent with data.</summary>
internal static class AgentCards
{
    public static FrameworkElement Build(AgentScanResult? result, bool showCost, bool anyEnabled)
    {
        if (!anyEnabled) return Message("AI agents are turned off", "Turn on Claude Code or Codex in Kitbar's settings for this feature.");
        if (result is null) return Message("Reading agent logs…", "");
        var agents = result.Snapshots.Where(s => s.HasData).ToList();
        if (agents.Count == 0)
            return Message("No AI agent activity yet",
                "Kitbar reads the logs Claude Code (~/.claude/projects) and Codex (~/.codex/sessions) keep on this PC. " +
                "Start a session and it shows up here within a few seconds. Nothing leaves your computer.");

        var grid = new UniformGrid { Rows = 1, Columns = agents.Count, Margin = new Thickness(4) };
        var now = result.At;
        foreach (var a in agents) grid.Children.Add(Card(a, now, showCost));
        return grid;
    }

    private static FrameworkElement Message(string title, string body)
    {
        var text = IslandStyle.Label(body, 12, color: IslandStyle.Muted);
        text.TextWrapping = TextWrapping.Wrap;
        text.TextTrimming = TextTrimming.None;
        return new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 0, 24, 0),
            Children = { IslandStyle.Label("✳  " + title, 15, bold: true), Gap(6), text },
        };
    }

    private static Border Card(AgentSnapshot a, DateTimeOffset now, bool showCost)
    {
        var working = a.Working;
        var stack = new StackPanel();

        // header: dot, name, status
        var header = new DockPanel { LastChildFill = true };
        var dot = new Ellipse
        {
            Width = 8, Height = 8, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center,
            Fill = working is null ? IslandStyle.Muted : IslandStyle.Good,
        };
        var state = IslandStyle.Label(working is null ? "idle" : "working", 11, color: working is null ? IslandStyle.Muted : IslandStyle.Good);
        state.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(dot, Dock.Left);
        DockPanel.SetDock(state, Dock.Right);
        header.Children.Add(dot);
        header.Children.Add(state);
        header.Children.Add(IslandStyle.Label(a.Name, 13, bold: true));
        stack.Children.Add(header);

        // what it is doing
        string activity = working is not null
            ? $"{Named(working.Project)} · {AgentFormat.Duration(working.RunLength)}"
            : a.Latest is { } last ? $"last: {Named(last.Project)} · {AgentFormat.Duration(now - last.LastWrite)} ago" : "no recent sessions";
        stack.Children.Add(Muted(activity, 11, new Thickness(15, 0, 0, 6)));

        // today
        var today = Value("Today", Tokens(a.Today) + Money(a.TodayCost, a.HasUnpriced && a.TodayCost == 0, showCost));
        today.ToolTip = $"Input {AgentFormat.Tokens(a.Today.Input)} · output {AgentFormat.Tokens(a.Today.Output)}\n" +
                        $"Cache write {AgentFormat.Tokens(a.Today.CacheWrite)} · cache read {AgentFormat.Tokens(a.Today.CacheRead)}";
        stack.Children.Add(today);

        // 5-hour window: Codex reports its plan limits, Claude's block is computed from message times
        if (a.PrimaryLimit is { } limit)
        {
            stack.Children.Add(Value(WindowName(limit.WindowMinutes, "Limit"), $"{limit.UsedPercent:0}% used", Level(limit.UsedPercent)));
            stack.Children.Add(Muted(Resets(limit.ResetsAt, now) + (a.SecondaryLimit is { } week
                ? $" · {WindowName(week.WindowMinutes, "other").ToLowerInvariant()} {week.UsedPercent:0}%" : ""), 10.5, new Thickness(0, 0, 0, 2)));
        }
        else if (a.ActiveBlock is { } block)
        {
            stack.Children.Add(Value("5 h window", AgentFormat.Tokens(block.Tokens.Total) + " tok" + Money(block.Cost, block.HasUnpriced && block.Cost == 0, showCost)));
            stack.Children.Add(Muted(Resets(block.End, now), 10.5, new Thickness(0, 0, 0, 2)));
        }
        else
        {
            stack.Children.Add(Value("5 h window", "not started"));
            stack.Children.Add(Muted("starts with your next message", 10.5, new Thickness(0, 0, 0, 2)));
        }

        // last 7 days
        long weekTokens = a.Days.Sum(d => d.Tokens.Total);
        bool priced = showCost && a.WeekCost > 0;
        stack.Children.Add(Value("7 days", priced ? AgentFormat.Money(a.WeekCost) : AgentFormat.Tokens(weekTokens) + " tok"));
        stack.Children.Add(Bars(a.Days, priced));

        // top models
        if (a.TopModels.Count > 0)
            stack.Children.Add(Muted(string.Join(" · ", a.TopModels.Select(m => m.Model)), 10.5, new Thickness(0, 3, 0, 0)));

        return new Border
        {
            Background = IslandStyle.Card, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(4), Child = stack, ClipToBounds = true,
        };
    }

    private static string Named(string project) => project.Length > 0 ? project : "session";

    private static string Tokens(TokenCounts t) => AgentFormat.Tokens(t.Total) + " tok";

    private static string Money(double cost, bool onlyUnpriced, bool showCost) =>
        !showCost || onlyUnpriced ? "" : " · " + AgentFormat.Money(cost);

    private static string WindowName(int minutes, string fallback) => minutes switch
    {
        300 => "5 h limit",
        10080 => "Weekly",
        > 0 and < 1440 => $"{minutes / 60} h limit",
        >= 1440 => $"{minutes / 1440} d limit",
        _ => fallback,
    };

    private static string Resets(DateTimeOffset? at, DateTimeOffset now) =>
        at is not { } t ? "reset time unknown" : t <= now ? "resetting now" : "resets in " + AgentFormat.Duration(t - now);

    private static Brush Level(double percent) => percent >= 90 ? IslandStyle.Bad : percent >= 70 ? IslandStyle.Warn : IslandStyle.Text;

    private static FrameworkElement Value(string label, string value, Brush? color = null)
    {
        var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
        var l = IslandStyle.Label(label, 11.5, color: IslandStyle.Muted);
        l.Width = 70;
        DockPanel.SetDock(l, Dock.Left);
        row.Children.Add(l);
        row.Children.Add(IslandStyle.Label(value, 12, bold: true, color: color));
        return row;
    }

    private static TextBlock Muted(string text, double size, Thickness margin)
    {
        var t = IslandStyle.Label(text, size, color: IslandStyle.Muted);
        t.Margin = margin;
        return t;
    }

    private static FrameworkElement Gap(double h) => new Border { Height = h };

    /// <summary>Seven tiny bars, oldest first; today in the accent color.</summary>
    private static FrameworkElement Bars(IReadOnlyList<DayUsage> days, bool byCost)
    {
        var values = days.Select(d => byCost ? d.Cost : d.Tokens.Total).ToList();
        double max = Math.Max(values.DefaultIfEmpty(0).Max(), 1e-9);
        var grid = new UniformGrid { Rows = 1, Columns = Math.Max(1, days.Count), Height = 22, Margin = new Thickness(0, 4, 0, 0) };
        for (int i = 0; i < days.Count; i++)
        {
            var d = days[i];
            double h = values[i] <= 0 ? 2 : Math.Max(3, values[i] / max * 22);
            grid.Children.Add(new Border
            {
                Height = h, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(2, 0, 2, 0), CornerRadius = new CornerRadius(2),
                Background = i == days.Count - 1 ? IslandStyle.Accent : values[i] <= 0 ? IslandStyle.Background : IslandStyle.Muted,
                ToolTip = $"{d.Date:ddd d MMM}: {AgentFormat.Tokens(d.Tokens.Total)} tokens" + (byCost ? $" · {AgentFormat.Money(d.Cost)}" : ""),
            });
        }
        return grid;
    }
}
