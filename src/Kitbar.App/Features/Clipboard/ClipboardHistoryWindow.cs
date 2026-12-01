// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kitbar.App.UI;
using Kitbar.Core.Clipboard;

namespace Kitbar.App.Features.Clipboard;

/// <summary>Search box + list. Enter pastes, Ctrl+P pins, Delete removes, Ctrl+1…9 pastes by position, Esc closes.</summary>
internal sealed class ClipboardHistoryWindow : Window
{
    private readonly ClipboardHistoryModule _module;
    private readonly TextBox _search = new() { FontSize = 15, Padding = new Thickness(8, 6, 8, 6) };
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0), Background = null };
    private IntPtr _target;

    public ClipboardHistoryWindow(ClipboardHistoryModule module)
    {
        _module = module;
        Title = "Clipboard history";
        Width = 560;
        Height = 480;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        BorderThickness = new Thickness(1);
        SetResourceReference(BorderBrushProperty, Theme.Stroke);
        Ui.ApplyWindowBackground(this);

        var hint = Ui.Muted("Enter paste · Ctrl+P pin · Del remove · Ctrl+1…9 quick paste · Esc close");
        hint.Margin = new Thickness(12, 4, 12, 8);
        var root = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(_search, Dock.Top);
        DockPanel.SetDock(hint, Dock.Bottom);
        root.Children.Add(_search);
        root.Children.Add(hint);
        _list.Margin = new Thickness(0, 8, 0, 0);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        root.Children.Add(_list);
        Content = root;

        _search.TextChanged += (_, _) => Fill();
        _list.MouseDoubleClick += (_, _) => UseSelected();
        PreviewKeyDown += OnKey;
        Deactivated += (_, _) => Hide();
        _module.Model.Changed += OnModelChanged;
        Closed += (_, _) => _module.Model.Changed -= OnModelChanged;
    }

    private void OnModelChanged() => Dispatcher.BeginInvoke(() => { if (IsVisible) Fill(); });

    public void Open(IntPtr target)
    {
        _target = target;
        _search.Text = "";
        Fill();
        Show();
        Activate();
        _search.Focus();
    }

    private void Fill()
    {
        var selectedId = (_list.SelectedItem as ListBoxItem)?.Tag is ClipEntry e ? e.Id : null;
        _list.Items.Clear();
        int n = 0;
        foreach (var entry in _module.Model.Search(_search.Text).Take(300))
        {
            n++;
            _list.Items.Add(new ListBoxItem { Tag = entry, Content = Row(entry, n), Padding = new Thickness(8, 6, 8, 6) });
        }
        if (_list.Items.Count == 0) return;
        _list.SelectedIndex = Math.Max(0, _list.Items.Cast<ListBoxItem>().ToList().FindIndex(i => ((ClipEntry)i.Tag).Id == selectedId));
        _list.ScrollIntoView(_list.SelectedItem);
    }

    private static FrameworkElement Row(ClipEntry e, int n)
    {
        FrameworkElement body;
        if (e.Kind == ClipKind.Image && File.Exists(e.Text))
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(e.Text);
            bmp.DecodePixelHeight = 64;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            body = new Image { Source = bmp, Height = 64, HorizontalAlignment = HorizontalAlignment.Left, Stretch = Stretch.Uniform };
        }
        else
        {
            var text = e.Kind == ClipKind.Files
                ? "📁 " + string.Join(", ", e.Text.Split('\n').Select(Path.GetFileName))
                : e.Text.Replace("\r", "").Trim();
            var lines = text.Split('\n');
            var preview = string.Join("\n", lines.Take(2)) + (lines.Length > 2 ? " …" : "");
            if (preview.Length > 240) preview = preview[..240] + "…";
            body = Ui.Label(preview);
            ((TextBlock)body).TextTrimming = TextTrimming.CharacterEllipsis;
            ((TextBlock)body).MaxHeight = 42;
        }
        var meta = Ui.Muted((e.Pinned ? "★ Pinned · " : "") + Age(e.At) + (n <= 9 ? $" · Ctrl+{n}" : ""));
        return Ui.Stack(body, meta);
    }

    private static string Age(DateTime at)
    {
        var d = DateTime.Now - at;
        return d.TotalMinutes < 1 ? "just now" : d.TotalHours < 1 ? $"{(int)d.TotalMinutes} min ago"
            : d.TotalDays < 1 ? $"{(int)d.TotalHours} h ago" : at.ToString("d MMM");
    }

    private ClipEntry? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as ClipEntry;

    private void UseSelected(int? index = null)
    {
        if (index is int i && i < _list.Items.Count) _list.SelectedIndex = i;
        if (Selected is not { } entry) return;
        Hide();
        _ = _module.UseAsync(entry, _target, paste: true);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        bool ctrl = (System.Windows.Input.Keyboard.Modifiers & ModifierKeys.Control) != 0;
        switch (e.Key)
        {
            case Key.Escape: Hide(); break;
            case Key.Enter: UseSelected(); break;
            case Key.Down: Move(1); break;
            case Key.Up: Move(-1); break;
            case Key.P when ctrl: if (Selected is { } p) _module.Model.TogglePin(p.Id); break;
            case Key.Delete when ctrl || _search.Text.Length == 0 || !_search.IsKeyboardFocused:
                if (Selected is { } d) _module.Model.Remove(d.Id);
                break;
            case >= Key.D1 and <= Key.D9 when ctrl: UseSelected(e.Key - Key.D1); break;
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
