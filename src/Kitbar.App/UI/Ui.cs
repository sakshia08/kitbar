// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Kitbar.App.UI;

/// <summary>Small helpers so feature UIs look consistent without a XAML file each.</summary>
public static class Ui
{
    public static TextBlock Heading(string text, double size = 20) => Themed(new TextBlock
    {
        Text = text, FontSize = size, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8),
    });

    public static TextBlock Label(string text, bool bold = false) => Themed(new TextBlock
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center,
    });

    public static TextBlock Muted(string text) => Themed(new TextBlock
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 2, 0, 0),
    }, Theme.Muted);

    public static Button Button(string text, Action onClick, bool accent = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(12, 5, 12, 6) };
        if (accent) b.SetResourceReference(Control.StyleProperty, "AccentButtonStyle");
        b.Click += (_, _) => onClick();
        return b;
    }

    public static CheckBox Toggle(string text, bool value, Action<bool> changed)
    {
        var c = new CheckBox { Content = text, IsChecked = value, Margin = new Thickness(0, 2, 0, 2) };
        c.Checked += (_, _) => changed(true);
        c.Unchecked += (_, _) => changed(false);
        return c;
    }

    public static StackPanel Stack(params UIElement?[] children) => Stack(Orientation.Vertical, children);

    public static StackPanel Horizontal(params UIElement?[] children)
    {
        var s = Stack(Orientation.Horizontal, children);
        return s;
    }

    private static StackPanel Stack(Orientation o, UIElement?[] children)
    {
        var s = new StackPanel { Orientation = o };
        foreach (var c in children) if (c is not null) s.Children.Add(c);
        return s;
    }

    public static WrapPanel Wrap(params UIElement[] children)
    {
        var w = new WrapPanel();
        foreach (var c in children) w.Children.Add(c);
        return w;
    }

    /// <summary>A label on the left, a control on the right.</summary>
    public static Grid Row(string label, UIElement control, string? hint = null)
    {
        var g = new Grid { Margin = new Thickness(0, 6, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = Stack(Label(label), hint is null ? null : Muted(hint));
        left.VerticalAlignment = VerticalAlignment.Center;
        left.Margin = new Thickness(0, 0, 16, 0);
        g.Children.Add(left);
        if (control is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        g.Children.Add(control);
        return g;
    }

    public static Border Card(UIElement content, string? title = null, Thickness? margin = null)
    {
        var inner = title is null ? content : Stack(Label(title, bold: true), Spacer(6), content);
        var b = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 12, 14, 12), BorderThickness = new Thickness(1),
            Margin = margin ?? new Thickness(0, 0, 0, 10), Child = inner,
        };
        b.SetResourceReference(Border.BackgroundProperty, Theme.Card);
        b.SetResourceReference(Border.BorderBrushProperty, Theme.Stroke);
        return b;
    }

    public static FrameworkElement Spacer(double h = 8) => new Border { Height = h };

    public static ComboBox Combo<T>(IEnumerable<T> items, T selected, Func<T, string> label, Action<T> changed)
    {
        var list = items.ToList();
        var c = new ComboBox { MinWidth = 160 };
        foreach (var i in list) c.Items.Add(new ComboBoxItem { Content = label(i), Tag = i });
        c.SelectedIndex = Math.Max(0, list.FindIndex(i => EqualityComparer<T>.Default.Equals(i, selected)));
        c.SelectionChanged += (_, _) => { if (c.SelectedItem is ComboBoxItem { Tag: T t }) changed(t); };
        return c;
    }

    public static T Themed<T>(T tb, string brush = Theme.Text) where T : TextBlock
    {
        tb.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return tb;
    }

    public static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };

    public static void ApplyWindowBackground(Window w) => w.SetResourceReference(Control.BackgroundProperty, Theme.Background);

    public static Brush Accent => (Brush)Application.Current.Resources[Theme.Accent];
}
