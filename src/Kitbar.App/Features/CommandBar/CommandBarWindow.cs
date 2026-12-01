// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;

namespace Kitbar.App.Features.CommandBar;

internal sealed class CommandBarWindow : Window
{
    private readonly Func<string, List<CommandItem>> _search;
    private readonly TextBox _box = new() { FontSize = 20, Padding = new Thickness(12, 8, 12, 8), BorderThickness = new Thickness(0) };
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0), Background = null, MaxHeight = 420 };
    private IntPtr _target;

    public CommandBarWindow(Func<string, List<CommandItem>> search)
    {
        _search = search;
        Title = "Command Bar";
        Width = 640;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        BorderThickness = new Thickness(1);
        SetResourceReference(BorderBrushProperty, Theme.Stroke);
        Ui.ApplyWindowBackground(this);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.Margin = new Thickness(6, 0, 6, 6);
        Content = Ui.Stack(_box, _list);

        _box.TextChanged += (_, _) => Refresh();
        _list.MouseDoubleClick += (_, _) => RunSelected();
        PreviewKeyDown += OnKey;
        Deactivated += (_, _) => Hide();
    }

    public void Open(IntPtr target)
    {
        _target = target;
        _box.Text = "";
        Refresh();
        var wa = SystemParameters.WorkArea;
        Left = wa.Left + (wa.Width - Width) / 2;
        Top = wa.Top + wa.Height * 0.2;
        Show();
        Activate();
        _box.Focus();
    }

    private void Refresh()
    {
        _list.Items.Clear();
        List<CommandItem> items;
        try { items = _search(_box.Text); }
        catch (Exception ex) { Log.Error("Command Bar search failed", ex); items = []; }
        foreach (var item in items)
        {
            var kind = Ui.Muted(item.Kind);
            kind.VerticalAlignment = VerticalAlignment.Center;
            kind.Margin = new Thickness(12, 0, 0, 0);
            var row = new DockPanel();
            DockPanel.SetDock(kind, Dock.Right);
            row.Children.Add(kind);
            var title = Ui.Label(item.Title);
            title.FontSize = 15;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            title.TextWrapping = TextWrapping.NoWrap;
            var sub = Ui.Muted(item.Subtitle);
            sub.TextTrimming = TextTrimming.CharacterEllipsis;
            sub.TextWrapping = TextWrapping.NoWrap;
            row.Children.Add(Ui.Stack(title, sub));
            _list.Items.Add(new ListBoxItem { Content = row, Tag = item, Padding = new Thickness(10, 6, 10, 6), HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }
        _list.Visibility = _list.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_list.Items.Count > 0) _list.SelectedIndex = 0;
    }

    private void RunSelected()
    {
        if ((_list.SelectedItem as ListBoxItem)?.Tag is not CommandItem item) return;
        Hide();
        try { item.Run(_target); }
        catch (Exception ex) { Log.Error($"Command '{item.Title}' failed", ex); Osd.Show("That didn't work: " + ex.Message); }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Hide(); break;
            case Key.Enter: RunSelected(); break;
            case Key.Down: Move(1); break;
            case Key.Up: Move(-1); break;
            case Key.PageDown: Move(8); break;
            case Key.PageUp: Move(-8); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Move(int delta)
    {
        if (_list.Items.Count == 0) return;
        _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + delta, 0, _list.Items.Count - 1);
        _list.ScrollIntoView(_list.SelectedItem);
    }
}
