// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.UI;

namespace Kitbar.App.Features.Launcher;

public sealed class QuickPanelSettings
{
    public string Shortcut { get; set; } = "Ctrl+Alt+Win+Q";
    public bool CloseAfterRun { get; set; } = true;
    public double? Left { get; set; }
    public double? Top { get; set; }
    public List<LauncherItem> Items { get; set; } =
    [
        LauncherItem.Command("screenshot.area"), LauncherItem.Command("screenOCR.capture"), LauncherItem.Command("colorPicker.pick"),
        LauncherItem.Command("clipboardHistory.open"), LauncherItem.Command("scratchpad.open"), LauncherItem.Command("quickToggles.dark"),
        LauncherItem.Command("micMute.toggle"), LauncherItem.Command("keepAwake.toggle"), LauncherItem.Command("commandBar.open"),
    ];
}

/// <summary>A floating palette of favorite tools.</summary>
public sealed class QuickPanelModule(FeatureContext ctx) : FeatureModule<QuickPanelSettings>(ctx, "quickPanel"), ICommandProvider
{
    private Window? _window;

    protected override void OnStart()
    {
        CommandBar.AppIndex.Shared.Refresh();
        Hotkey(Settings.Shortcut, Toggle);
    }

    protected override void OnStop() { _window?.Close(); _window = null; }

    public void Toggle()
    {
        if (_window is not null) { _window.Close(); return; }
        var target = Native.GetForegroundWindow();
        var grid = new WrapPanel { Width = 3 * 104 };
        var win = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Topmost = true, ShowInTaskbar = false,
            SizeToContent = SizeToContent.WidthAndHeight, Title = "Quick panel", BorderThickness = new Thickness(1),
        };
        win.SetResourceReference(Control.BorderBrushProperty, Theme.Stroke);
        Ui.ApplyWindowBackground(win);
        foreach (var item in Settings.Items)
        {
            var label = ActionLibrary.LabelFor(item, Ctx);
            var tb = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            var b = new Button { Width = 96, Height = 64, Margin = new Thickness(4), Content = tb, ToolTip = label };
            var run = item;
            b.Click += async (_, _) =>
            {
                if (Settings.CloseAfterRun) win.Close();
                else win.Hide();
                await Task.Delay(120); // let the screen redraw without the panel (capture tools)
                ActionLibrary.Run(run, Ctx, target);
                if (!Settings.CloseAfterRun && _window == win) win.Show();
            };
            grid.Children.Add(b);
        }
        if (Settings.Items.Count == 0) grid.Children.Add(Ui.Muted("Add tools in Settings → Quick panel."));

        var close = new Button { Content = "✕", Padding = new Thickness(8, 0, 8, 2), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        close.Click += (_, _) => win.Close();
        var header = new DockPanel { Margin = new Thickness(10, 6, 6, 2), Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(Ui.Label("Quick panel", bold: true));
        header.MouseLeftButtonDown += (_, _) => win.DragMove();
        win.Content = Ui.Stack(header, new Border { Padding = new Thickness(6, 0, 6, 8), Child = grid });

        if (Settings.Left is double l && Settings.Top is double t) { win.Left = l; win.Top = t; }
        else win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        win.KeyDown += (_, e) => { if (e.Key == Key.Escape) win.Close(); };
        win.Closed += (_, _) =>
        {
            Settings.Left = win.Left;
            Settings.Top = win.Top;
            SaveSettings();
            _window = null;
        };
        _window = win;
        win.Show();
        // keep it on a visible screen if displays changed
        var vs = SystemParameters.VirtualScreenWidth;
        if (win.Left > SystemParameters.VirtualScreenLeft + vs - 40 || win.Top > SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 40)
        {
            win.Left = 100;
            win.Top = 100;
        }
        win.Activate();
    }

    public IEnumerable<CommandItem> Commands() => [new("Open quick panel", Settings.Shortcut, _ => Toggle(), Id: "quickPanel.open")];

    public override FrameworkElement CreateTile() => Ui.Stack(
        Ui.Wrap(Ui.Button("Open quick panel", Toggle, accent: true)),
        Ui.Muted($"{Settings.Shortcut} shows your favorite tools in a floating palette."));

    public override FrameworkElement CreateSettings()
    {
        var hk = new HotkeyBox(Settings.Shortcut);
        hk.HotkeyChanged += s => { Settings.Shortcut = s; SaveAndRestart(); };
        return Ui.Stack(
            Ui.Card(Ui.Stack(
                Ui.Row("Show / hide", hk),
                Ui.Toggle("Close the panel after running a tool", Settings.CloseAfterRun, v => { Settings.CloseAfterRun = v; SaveSettings(); }))),
            Ui.Card(ActionLibrary.Editor(Settings.Items, Ctx, SaveSettings, 24), "Tools"));
    }
}
