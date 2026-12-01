// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;

namespace Kitbar.App.Features.Tools;

public sealed class ScratchpadSettings
{
    public string Shortcut { get; set; } = "Ctrl+Alt+N";
    public bool AlwaysOnTop { get; set; } = true;
    public double FontSize { get; set; } = 14;
}

public sealed class ScratchNote
{
    public string Text { get; set; } = "";
}

/// <summary>Floating notes in tabs that save themselves.</summary>
public sealed class ScratchpadModule(FeatureContext ctx) : FeatureModule<ScratchpadSettings>(ctx, "scratchpad"), ICommandProvider
{
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(800) };
    private List<ScratchNote> _notes = [];
    private Window? _window;
    private TabControl? _tabs;

    private string StorePath => Path.Combine(Ctx.DataDir, "scratchpad.json");

    protected override void OnStart()
    {
        _notes = Load();
        _save.Tick += OnSaveTick;
        Hotkey(Settings.Shortcut, Toggle);
    }

    protected override void OnStop()
    {
        _save.Tick -= OnSaveTick;
        Persist();
        _window?.Close();
        _window = null;
    }

    private void OnSaveTick(object? s, EventArgs e) { _save.Stop(); Persist(); }

    private List<ScratchNote> Load()
    {
        try
        {
            if (File.Exists(StorePath))
                return JsonSerializer.Deserialize<List<ScratchNote>>(File.ReadAllText(StorePath)) is { Count: > 0 } list ? list : [new()];
        }
        catch (Exception ex) { Log.Error("Could not read scratchpad", ex); }
        return [new()];
    }

    private void Persist()
    {
        try { File.WriteAllText(StorePath, JsonSerializer.Serialize(_notes)); }
        catch (Exception ex) { Log.Error("Could not save scratchpad", ex); }
    }

    private void Toggle()
    {
        if (_window is { IsVisible: true, IsActive: true }) { _window.Hide(); return; }
        Open();
    }

    private void Open()
    {
        _window ??= CreateWindow();
        _window.Topmost = Settings.AlwaysOnTop;
        _window.Show();
        _window.Activate();
        (_tabs?.SelectedContent as TextBox)?.Focus();
    }

    private Window CreateWindow()
    {
        _tabs = new TabControl();
        foreach (var n in _notes) _tabs.Items.Add(Tab(n));
        _tabs.SelectedIndex = 0;

        var onTop = Ui.Toggle("On top", Settings.AlwaysOnTop, v => { Settings.AlwaysOnTop = v; SaveSettings(); if (_window is not null) _window.Topmost = v; });
        var bar = Ui.Horizontal(
            Ui.Button("New note", () => { var n = new ScratchNote(); _notes.Add(n); _tabs.Items.Add(Tab(n)); _tabs.SelectedIndex = _tabs.Items.Count - 1; Changed(); }),
            Ui.Button("Delete note", DeleteCurrent),
            Ui.Button("Copy all", () => { if (_tabs.SelectedContent is TextBox t) ClipboardMonitor.Retry(() => System.Windows.Clipboard.SetText(t.Text)); }),
            onTop);
        onTop.VerticalAlignment = VerticalAlignment.Center;
        bar.Margin = new Thickness(8, 8, 8, 2);
        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        _tabs.Margin = new Thickness(8, 4, 8, 8);
        root.Children.Add(_tabs);

        var w = new Window
        {
            Title = "Scratchpad", Width = 480, Height = 420, Content = root, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/kitbar.ico")),
        };
        Ui.ApplyWindowBackground(w);
        w.Closing += (_, e) =>
        {
            Persist();
            if (!IsRunning) return; // feature removed: really close
            e.Cancel = true;
            w.Hide();
        };
        return w;
    }

    private TabItem Tab(ScratchNote note)
    {
        var box = new TextBox
        {
            Text = note.Text, AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = Settings.FontSize,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), BorderThickness = new Thickness(0),
        };
        var tab = new TabItem { Header = Title(note), Content = box, Tag = note };
        box.TextChanged += (_, _) => { note.Text = box.Text; tab.Header = Title(note); Changed(); };
        return tab;
    }

    private static string Title(ScratchNote n)
    {
        var first = n.Text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "Untitled";
        return first.Length > 18 ? first[..18] + "…" : first;
    }

    private void DeleteCurrent()
    {
        if (_tabs?.SelectedItem is not TabItem { Tag: ScratchNote note } tab) return;
        if (note.Text.Trim().Length > 0 &&
            MessageBox.Show(_window!, "Delete this note?", "Scratchpad", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        _notes.Remove(note);
        _tabs.Items.Remove(tab);
        if (_notes.Count == 0) { var n = new ScratchNote(); _notes.Add(n); _tabs.Items.Add(Tab(n)); }
        _tabs.SelectedIndex = 0;
        Changed();
    }

    private void Changed() { _save.Stop(); _save.Start(); }

    public IEnumerable<CommandItem> Commands()
    {
        yield return new CommandItem("Open scratchpad", Settings.Shortcut, _ => Open(), Id: "scratchpad.open");
    }

    public override FrameworkElement CreateTile() => Ui.Stack(
        Ui.Wrap(Ui.Button("Open scratchpad", Open, accent: true)),
        Ui.Muted($"{Settings.Shortcut} shows or hides it."));

    public override FrameworkElement CreateSettings()
    {
        var hk = new HotkeyBox(Settings.Shortcut);
        hk.HotkeyChanged += s => { Settings.Shortcut = s; SaveAndRestart(); };
        return Ui.Card(Ui.Stack(
            Ui.Row("Show / hide shortcut", hk),
            Ui.Row("Text size", Ui.Combo([12.0, 14.0, 16.0, 18.0, 22.0], Settings.FontSize, s => $"{s:0} pt", s => { Settings.FontSize = s; SaveSettings(); })),
            Ui.Muted($"Notes are saved automatically to {StorePath}")));
    }
}
