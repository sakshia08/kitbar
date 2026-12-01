// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Kitbar.App.UI;

namespace Kitbar.App.Features.Launcher;

public sealed class ShelfSettings
{
    public string Shortcut { get; set; } = "Ctrl+Alt+Win+F";
    /// <summary>Shake the pointer while dragging something to make the shelf appear next to it.</summary>
    public bool ShakeToOpen { get; set; } = true;
    public bool RemoveAfterDragOut { get; set; } = true;
}

public sealed record ShelfItem(string Kind, string Value)
{
    public string Display => Kind == "File" ? "📄 " + System.IO.Path.GetFileName(Value.TrimEnd('\\')) : (Kind == "Link" ? "🔗 " : "📝 ") + OneLine(Value);
    private static string OneLine(string s) { var t = s.ReplaceLineEndings(" ").Trim(); return t.Length > 60 ? t[..60] + "…" : t; }
}

/// <summary>A temporary place to park files, text and links while you move between windows.</summary>
public sealed class ShelfModule(FeatureContext ctx) : FeatureModule<ShelfSettings>(ctx, "shelf"), ICommandProvider
{
    private readonly List<ShelfItem> _items = new();
    private ShelfWindow? _window;
    // shake detection (hook thread)
    private bool _buttonDown;
    private int _lastX, _dir, _reversals, _extremeX;
    private long _firstReversalAt;

    protected override void OnStart()
    {
        Hotkey(Settings.Shortcut, () => Toggle(nearCursor: false));
        if (Settings.ShakeToOpen) Track(Ctx.Mouse.Subscribe(OnMouse, priority: -10));
    }

    protected override void OnStop() { _window?.Close(); _window = null; }

    public void Toggle(bool nearCursor)
    {
        if (_window is { IsVisible: true } && !nearCursor) { _window.Close(); return; }
        Show(nearCursor);
    }

    private void Show(bool nearCursor)
    {
        if (_window is null)
        {
            _window = new ShelfWindow(this);
            _window.Closed += (_, _) => _window = null;
        }
        if (nearCursor)
        {
            Native.GetCursorPos(out var p);
            _window.ShowNear(p);
        }
        else _window.ShowDefault();
    }

    internal IReadOnlyList<ShelfItem> Items => _items;
    internal bool RemoveAfterDragOut => Settings.RemoveAfterDragOut;

    internal void Add(IEnumerable<ShelfItem> items)
    {
        foreach (var i in items) if (!_items.Contains(i)) _items.Add(i);
        NotifyUpdated();
    }

    internal void Remove(IEnumerable<ShelfItem> items)
    {
        foreach (var i in items.ToList()) _items.Remove(i);
        NotifyUpdated();
    }

    internal void Clear() { _items.Clear(); NotifyUpdated(); }

    // Hook thread: count quick left/right direction changes (each after at least 25 px of travel) while the left button is held.
    private bool OnMouse(MouseEvent e)
    {
        switch (e.Message)
        {
            case Native.WM_LBUTTONDOWN:
                _buttonDown = true;
                _lastX = _extremeX = e.X;
                _dir = 0;
                _reversals = 0;
                break;
            case Native.WM_LBUTTONUP:
                _buttonDown = false;
                break;
            case Native.WM_MOUSEMOVE when _buttonDown:
                int dir = Math.Sign(e.X - _lastX);
                if (dir != 0 && dir != _dir)
                {
                    // _lastX is the turning point; _extremeX is where the previous run started
                    if (_dir != 0 && Math.Abs(_lastX - _extremeX) >= 25)
                    {
                        long now = Environment.TickCount64;
                        if (_reversals == 0 || now - _firstReversalAt > 900) { _reversals = 0; _firstReversalAt = now; }
                        if (++_reversals >= 4)
                        {
                            _reversals = 0;
                            Ctx.Dispatcher.BeginInvoke(() => Show(nearCursor: true));
                        }
                    }
                    _dir = dir;
                    _extremeX = _lastX;
                }
                _lastX = e.X;
                break;
        }
        return false;
    }

    public IEnumerable<CommandItem> Commands() => [new("Show shelf", Settings.Shortcut, _ => Toggle(nearCursor: false), Id: "shelf.toggle")];

    public override FrameworkElement CreateTile()
    {
        var text = Ui.Muted("");
        return Bind(Ui.Stack(Ui.Wrap(Ui.Button("Show shelf", () => Toggle(nearCursor: false), accent: true)), text),
            () => text.Text = $"{_items.Count} item(s) parked · {Settings.Shortcut}{(Settings.ShakeToOpen ? " · or shake while dragging" : "")}");
    }

    public override FrameworkElement CreateSettings()
    {
        var hk = new HotkeyBox(Settings.Shortcut);
        hk.HotkeyChanged += s => { Settings.Shortcut = s; SaveAndRestart(); };
        return Ui.Card(Ui.Stack(
            Ui.Row("Show / hide", hk),
            Ui.Toggle("Shake the pointer while dragging to open the shelf next to it", Settings.ShakeToOpen, v => { Settings.ShakeToOpen = v; SaveAndRestart(); }),
            Ui.Toggle("Remove items once dragged out", Settings.RemoveAfterDragOut, v => { Settings.RemoveAfterDragOut = v; SaveSettings(); }),
            Ui.Muted("The shelf only remembers where things are; files stay in their folders until you drop them somewhere.")));
    }
}

internal sealed class ShelfWindow : Window
{
    private readonly ShelfModule _module;
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Extended, BorderThickness = new Thickness(0), Background = null, AllowDrop = true };
    private readonly TextBlock _empty = Ui.Muted("Drop files, text or links here");
    private Point? _dragStart;

    public ShelfWindow(ShelfModule module)
    {
        _module = module;
        Title = "Shelf";
        Width = 260;
        Height = 320;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false; // never steal focus from a drag in progress
        AllowDrop = true;
        BorderThickness = new Thickness(1);
        SetResourceReference(BorderBrushProperty, Theme.Stroke);
        Ui.ApplyWindowBackground(this);

        var close = new Button { Content = "✕", Padding = new Thickness(8, 0, 8, 2), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        close.Click += (_, _) => Close();
        var clear = Ui.Button("Clear", () => { _module.Clear(); Refresh(); });
        clear.Margin = new Thickness(0, 0, 4, 0);
        var header = new DockPanel { Margin = new Thickness(10, 6, 6, 4), Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(clear, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(clear);
        header.Children.Add(Ui.Label("Shelf", bold: true));
        header.MouseLeftButtonDown += (_, _) => DragMove();

        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        var body = new Grid { Margin = new Thickness(6, 0, 6, 10) };
        body.Children.Add(_empty);
        body.Children.Add(_list);
        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(body);
        Content = root;

        Drop += OnDrop;
        DragOver += (_, e) => { e.Effects = DragDropEffects.Copy | DragDropEffects.Link; e.Handled = true; };
        _list.PreviewMouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(_list);
        _list.PreviewMouseMove += OnListMove;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            if (e.Key == Key.Delete) { _module.Remove(_list.SelectedItems.Cast<ListBoxItem>().Select(i => (ShelfItem)i.Tag)); Refresh(); }
        };
        Refresh();
    }

    public void ShowDefault()
    {
        if (!IsVisible)
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Right - Width - 16;
            Top = wa.Top + (wa.Height - Height) / 2;
        }
        Show();
        Activate();
    }

    public void ShowNear(Native.POINT p)
    {
        Show();
        Placement.NearCursor(this, 60, -120);
    }

    private void Refresh()
    {
        _list.Items.Clear();
        foreach (var item in _module.Items)
            _list.Items.Add(new ListBoxItem { Content = item.Display, Tag = item, ToolTip = item.Value, Padding = new Thickness(6, 4, 6, 4) });
        _empty.Visibility = _module.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        var added = new List<ShelfItem>();
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            added.AddRange(files.Select(f => new ShelfItem("File", f)));
        else if (e.Data.GetData(DataFormats.UnicodeText) is string text && text.Trim().Length > 0)
        {
            var t = text.Trim();
            bool link = Uri.TryCreate(t, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);
            added.Add(new ShelfItem(link ? "Link" : "Text", t));
        }
        _module.Add(added);
        Refresh();
        e.Handled = true;
    }

    private void OnListMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragStart is not { } start) return;
        var d = e.GetPosition(_list) - start;
        if (Math.Abs(d.X) < 6 && Math.Abs(d.Y) < 6) return;
        _dragStart = null;
        var items = _list.SelectedItems.Cast<ListBoxItem>().Select(i => (ShelfItem)i.Tag).ToList();
        if (items.Count == 0) return;
        var data = new DataObject();
        var files = items.Where(i => i.Kind == "File").Select(i => i.Value).ToArray();
        if (files.Length > 0)
        {
            var sc = new StringCollection();
            sc.AddRange(files);
            data.SetFileDropList(sc);
        }
        var texts = items.Where(i => i.Kind != "File").Select(i => i.Value).ToList();
        if (texts.Count > 0) data.SetText(string.Join(Environment.NewLine, texts));
        var result = DragDrop.DoDragDrop(_list, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        if (result != DragDropEffects.None && _module.RemoveAfterDragOut)
        {
            _module.Remove(items);
            Refresh();
        }
    }
}
