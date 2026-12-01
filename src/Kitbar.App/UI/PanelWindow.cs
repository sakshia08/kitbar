// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Kitbar.App.Hosting;
using Kitbar.Core.Features;
using Forms = System.Windows.Forms;

namespace Kitbar.App.UI;

/// <summary>The flyout that opens from the tray icon: one card per installed feature.</summary>
public sealed class PanelWindow : Window
{
    private readonly FeatureHost _host;
    private readonly Action _openSettings;
    private readonly StackPanel _cards = new();
    private bool _dirty = true;
    private DateTime _hiddenAt;

    private readonly Kitbar.Core.Settings.SettingsStore _settings;

    public PanelWindow(FeatureHost host, Kitbar.Core.Settings.SettingsStore settings, Action openSettings)
    {
        _host = host;
        _settings = settings;
        _openSettings = openSettings;
        Title = AppInfo.Name;
        Width = 380;
        MaxHeight = 680;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Ui.ApplyWindowBackground(this);
        BorderThickness = new Thickness(1);
        SetResourceReference(BorderBrushProperty, Theme.Stroke);

        var gear = new Button { Content = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Padding = new Thickness(8, 4, 8, 4), ToolTip = "Settings" };
        gear.Click += (_, _) => { Hide(); _openSettings(); };
        var header = new DockPanel { Margin = new Thickness(16, 14, 12, 10) };
        DockPanel.SetDock(gear, Dock.Right);
        header.Children.Add(gear);
        header.Children.Add(Ui.Heading(AppInfo.Name, 18));

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        _cards.Margin = new Thickness(12, 0, 12, 4);
        root.Children.Add(Ui.Scroll(_cards));
        Content = root;

        host.Changed += () => _dirty = true;
        Deactivated += (_, _) => { Hide(); _hiddenAt = DateTime.UtcNow; Services.MemoryTrim.Soon(); };
        SourceInitialized += (_, _) => RoundCorners();
        SizeChanged += (_, _) => Position();
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Hide(); };
    }

    public void Toggle()
    {
        // A click on the tray icon first deactivates (hides) us; don't immediately reopen.
        if (IsVisible || (DateTime.UtcNow - _hiddenAt).TotalMilliseconds < 250) { Hide(); return; }
        if (_dirty) Rebuild();
        Show();
        Position();
        Activate();
    }

    public void MarkDirty() => _dirty = true;

    private void Rebuild()
    {
        _dirty = false;
        _cards.Children.Clear();
        var layout = _settings.Section<PanelSettings>(PanelSettings.Key);
        var running = _host.Running.ToDictionary(m => m.Id);
        foreach (var id in layout.Sort(running.Keys).Where(id => !layout.Hidden.Contains(id)))
        {
            var module = running[id];
            FrameworkElement? tile;
            try { tile = module.CreateTile(); }
            catch (Exception ex) { Services.Log.Error($"Tile {module.Id} failed", ex); continue; }
            if (tile is null) continue;
            _cards.Children.Add(Ui.Card(tile, FeatureCatalog.Find(module.Id)?.Name));
        }
        if (_cards.Children.Count == 0)
            _cards.Children.Add(Ui.Card(Ui.Stack(
                Ui.Label("No features installed yet."),
                Ui.Spacer(),
                Ui.Button("Choose features", () => { Hide(); _openSettings(); }, accent: true))));
    }

    private void Position()
    {
        if (!IsVisible) return;
        var cursor = Forms.Cursor.Position;
        var wa = Forms.Screen.FromPoint(cursor).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        double left = wa.Right / dpi.DpiScaleX - ActualWidth - 12;
        bool taskbarTop = cursor.Y < wa.Top + wa.Height / 2;
        double top = taskbarTop ? wa.Top / dpi.DpiScaleY + 12 : wa.Bottom / dpi.DpiScaleY - ActualHeight - 12;
        Left = left;
        Top = top;
    }

    private void RoundCorners()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int pref = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(hwnd, 33, ref pref, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}
