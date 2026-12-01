// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Kitbar.Core.Color;
using WpfClipboard = System.Windows.Clipboard;

namespace Kitbar.App.Features.Capture;

public sealed class ColorPickerSettings
{
    public string Shortcut { get; set; } = "Ctrl+Alt+Win+P";
    /// <summary>HEX, RGB, HSL, WPF or Float.</summary>
    public string CopyFormat { get; set; } = "HEX";
    public bool ShowDetails { get; set; } = true;
    public List<string> Recent { get; set; } = [];
}

/// <summary>Pick any pixel on screen with a magnifier; its value is copied in your favorite format.</summary>
public sealed class ColorPickerModule(FeatureContext ctx) : FeatureModule<ColorPickerSettings>(ctx, "colorPicker"), ICommandProvider
{
    protected override void OnStart() => Hotkey(Settings.Shortcut, () => _ = PickAsync());

    public async Task PickAsync()
    {
        try
        {
            var sel = await RegionSelector.SelectAsync(SelectMode.Point, "Click a pixel to copy its color · arrow keys nudge · Esc: cancel");
            if (sel?.Image is not { } image) return;
            var (r, g, b) = ScreenCapture.PixelAt(image, 0, 0);
            var hex = ColorFormats.Hex(r, g, b);
            Settings.Recent.Remove(hex);
            Settings.Recent.Insert(0, hex);
            if (Settings.Recent.Count > 12) Settings.Recent.RemoveRange(12, Settings.Recent.Count - 12);
            SaveSettings();
            var value = ColorFormats.All(r, g, b).FirstOrDefault(f => f.Label == Settings.CopyFormat)?.Value ?? hex;
            ClipboardMonitor.Retry(() => WpfClipboard.SetText(value));
            NotifyUpdated();
            if (Settings.ShowDetails) ShowDetails(r, g, b);
            else Osd.Show($"🎨 {value} copied");
        }
        catch (Exception ex) { Log.Error("Color picker failed", ex); }
    }

    private static void ShowDetails(byte r, byte g, byte b)
    {
        var swatch = new Border
        {
            Height = 64, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromRgb(r, g, b)),
            Child = new TextBlock
            {
                Text = "Copied", Margin = new Thickness(10, 6, 0, 0), FontWeight = FontWeights.SemiBold,
                Foreground = ColorFormats.IsLight(r, g, b) ? Brushes.Black : Brushes.White,
            },
        };
        var list = Ui.Stack(swatch, Ui.Spacer(8));
        var win = new Window
        {
            WindowStyle = WindowStyle.ToolWindow, ResizeMode = ResizeMode.NoResize, Topmost = true, ShowInTaskbar = false,
            SizeToContent = SizeToContent.WidthAndHeight, Title = ColorFormats.Hex(r, g, b), Content = new Border { Padding = new Thickness(12), Child = list },
        };
        foreach (var f in ColorFormats.All(r, g, b))
        {
            var copy = Ui.Button("Copy", () => { ClipboardMonitor.Retry(() => WpfClipboard.SetText(f.Value)); Osd.Show($"{f.Value} copied"); win.Close(); });
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), MinWidth = 300 };
            DockPanel.SetDock(copy, Dock.Right);
            row.Children.Add(copy);
            var label = Ui.Label($"{f.Label,-6} {f.Value}");
            label.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            row.Children.Add(label);
            list.Children.Add(row);
        }
        Ui.ApplyWindowBackground(win);
        win.Deactivated += (_, _) => win.Close();
        win.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) win.Close(); };
        win.WindowStartupLocation = WindowStartupLocation.Manual;
        win.Left = -10000;
        win.Show();
        Placement.NearCursor(win, 16, 16);
        win.Activate();
    }

    public IEnumerable<CommandItem> Commands() =>
        [new("Pick a color from the screen", Settings.Shortcut, t => _ = PickAsync(), Id: "colorPicker.pick")];

    public override FrameworkElement CreateTile()
    {
        var recent = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        return Bind(Ui.Stack(
            Ui.Wrap(Ui.Button("Pick a color", () => _ = PickAsync(), accent: true)),
            Ui.Muted($"{Settings.Shortcut} · copies {Settings.CopyFormat}"),
            recent), () =>
        {
            recent.Children.Clear();
            foreach (var hex in Settings.Recent)
            {
                var color = (Color)ColorConverter.ConvertFromString(hex);
                var b = new Button
                {
                    Width = 26, Height = 26, Margin = new Thickness(0, 0, 4, 4), ToolTip = hex + " (click to copy)", Padding = new Thickness(0),
                    Content = new Border { Background = new SolidColorBrush(color), Width = 20, Height = 20, CornerRadius = new CornerRadius(4) },
                };
                var value = hex;
                b.Click += (_, _) => { ClipboardMonitor.Retry(() => WpfClipboard.SetText(value)); Osd.Show($"{value} copied"); };
                recent.Children.Add(b);
            }
        });
    }

    public override FrameworkElement CreateSettings()
    {
        var hk = new HotkeyBox(Settings.Shortcut);
        hk.HotkeyChanged += s => { Settings.Shortcut = s; SaveAndRestart(); };
        return Ui.Card(Ui.Stack(
            Ui.Row("Shortcut", hk),
            Ui.Row("Copy as", Ui.Combo(["HEX", "RGB", "HSL", "WPF", "Float"], Settings.CopyFormat, f => f, f => { Settings.CopyFormat = f; SaveSettings(); })),
            Ui.Toggle("Show all formats after picking", Settings.ShowDetails, v => { Settings.ShowDetails = v; SaveSettings(); }),
            Ui.Button("Clear recent colors", () => { Settings.Recent.Clear(); SaveSettings(); NotifyUpdated(); })));
    }
}
