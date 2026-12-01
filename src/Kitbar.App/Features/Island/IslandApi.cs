// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Media;

namespace Kitbar.App.Features.Island;

/// <summary>
/// Something worth showing in the collapsed island pill (a running timer, a download, an agent at work…).
/// The highest <see cref="Priority"/> wins the pill; the others show as small dots.
/// </summary>
/// <param name="Key">Stable key, e.g. "timer.1".</param>
/// <param name="Priority">Rough scale: 100 recording/alerts, 80 timers, 60 music, 40 downloads/agents, 10 ambient.</param>
/// <param name="Glyph">One emoji or Segoe Fluent Icons character shown on the left.</param>
/// <param name="Text">Short text on the right (keep under ~28 characters).</param>
/// <param name="Accent">Optional color for the glyph/progress.</param>
/// <param name="Progress">0..1 to draw a thin progress line under the pill, null for none.</param>
/// <param name="Alert">True makes the pill pulse briefly (use for events like "battery 20%").</param>
/// <param name="OpenSection">Section title to open when the pill is clicked while this activity shows.</param>
public sealed record IslandActivity(
    string Key, int Priority, string Glyph, string Text,
    Brush? Accent = null, double? Progress = null, bool Alert = false, string? OpenSection = null);

/// <summary>
/// Implemented by Dynamic Island extension features (calendar, timer, downloads, agents…).
/// All members are called on the UI thread by the island.
/// </summary>
public interface IIslandExtension
{
    /// <summary>Tab title in the expanded island, or null for extensions without a section (e.g. gestures).</summary>
    string? SectionTitle { get; }

    /// <summary>Lower comes first among the tabs.</summary>
    int SectionOrder { get; }

    /// <summary>Builds the section content (about 480×220 DIPs; dark background, use light text). Called each time the tab opens.</summary>
    FrameworkElement? CreateSection();

    /// <summary>Current compact activities; polled about twice a second, so keep it cheap.</summary>
    IEnumerable<IslandActivity> Activities();
}

/// <summary>Colors and helpers so extension sections match the island's black glass look.</summary>
public static class IslandStyle
{
    public static readonly Brush Background = Frozen(Color.FromRgb(0x0B, 0x0B, 0x0E));
    public static readonly Brush Card = Frozen(Color.FromRgb(0x1C, 0x1C, 0x22));
    public static readonly Brush Text = Brushes.White;
    public static readonly Brush Muted = Frozen(Color.FromRgb(0xA0, 0xA0, 0xAA));
    public static readonly Brush Accent = Frozen(Color.FromRgb(0x8B, 0x7B, 0xFF));
    public static readonly Brush Good = Frozen(Color.FromRgb(0x3D, 0xD6, 0x8C));
    public static readonly Brush Warn = Frozen(Color.FromRgb(0xFF, 0xB0, 0x20));
    public static readonly Brush Bad = Frozen(Color.FromRgb(0xFF, 0x4D, 0x5E));

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public static System.Windows.Controls.TextBlock Label(string text, double size = 13, bool bold = false, Brush? color = null) => new()
    {
        Text = text, FontSize = size, Foreground = color ?? Text, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    /// <summary>A flat dark button that fits the island.</summary>
    public static System.Windows.Controls.Button Button(string content, Action onClick, double fontSize = 13)
    {
        var b = new System.Windows.Controls.Button
        {
            Content = content, FontSize = fontSize, Foreground = Text, Background = Card, BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 4, 10, 5), Margin = new Thickness(0, 0, 6, 6), Cursor = System.Windows.Input.Cursors.Hand,
        };
        b.Click += (_, _) => onClick();
        return b;
    }
}
