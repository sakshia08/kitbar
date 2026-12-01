// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.Core.Features;
using Kitbar.Core.Settings;
using Microsoft.Win32;

namespace Kitbar.App.UI;

public sealed class SettingsWindow : Window
{
    private readonly FeatureHost _host;
    private readonly SettingsStore _settings;
    private readonly ListBox _nav = new() { Width = 220, BorderThickness = new Thickness(0), Background = null };
    private readonly ContentControl _content = new();
    private string _filter = "";

    public SettingsWindow(FeatureHost host, SettingsStore settings)
    {
        _host = host;
        _settings = settings;
        Title = $"{AppInfo.Name} Settings";
        Width = 940;
        Height = 680;
        MinWidth = 700;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/kitbar.ico"));
        Ui.ApplyWindowBackground(this);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        _nav.Margin = new Thickness(8, 12, 8, 12);
        grid.Children.Add(_nav);
        _content.Margin = new Thickness(8, 16, 0, 0);
        Grid.SetColumn(_content, 1);
        grid.Children.Add(_content);
        Content = grid;

        _nav.SelectionChanged += (_, _) => ShowPage();
        host.Changed += OnHostChanged;
        Closed += (_, _) => host.Changed -= OnHostChanged;
        BuildNav("features");
    }

    private void OnHostChanged() => BuildNav((_nav.SelectedItem as ListBoxItem)?.Tag as string);

    public void ShowPage(string tag)
    {
        foreach (ListBoxItem item in _nav.Items)
            if ((string)item.Tag == tag) { _nav.SelectedItem = item; return; }
    }

    private void BuildNav(string? select)
    {
        _nav.Items.Clear();
        _nav.Items.Add(NavItem("General", "general"));
        _nav.Items.Add(NavItem("Features", "features"));
        foreach (var m in _host.Running)
        {
            var name = FeatureCatalog.Find(m.Id)?.Name ?? m.Id;
            _nav.Items.Add(NavItem(name, "module:" + m.Id));
        }
        ShowPage(select ?? "features");
        if (_nav.SelectedItem is null) ShowPage("features");
    }

    private static ListBoxItem NavItem(string text, string tag) => new() { Content = text, Tag = tag, Padding = new Thickness(10, 7, 10, 7) };

    private void ShowPage()
    {
        if (_nav.SelectedItem is not ListBoxItem { Tag: string tag }) return;
        FrameworkElement page = tag switch
        {
            "general" => GeneralPage(),
            "features" => FeaturesPage(),
            _ when tag.StartsWith("module:") => ModulePage(tag["module:".Length..]),
            _ => new Border(),
        };
        _content.Content = Ui.Scroll(new Border { Padding = new Thickness(8, 0, 28, 24), Child = page });
    }

    private FrameworkElement ModulePage(string id)
    {
        var module = _host.Running.FirstOrDefault(m => m.Id == id);
        var d = FeatureCatalog.Find(id)!;
        FrameworkElement? body = null;
        try { body = module?.CreateSettings(); }
        catch (Exception ex) { Log.Error($"Settings page {id} failed", ex); }
        return Ui.Stack(
            Ui.Heading(d.Name),
            Ui.Muted(d.Summary),
            Ui.Spacer(14),
            body ?? Ui.Card(Ui.Label("Nothing to configure. Use it from the tray panel.")),
            Ui.Spacer(8),
            Ui.Button("Remove this feature", () => _host.SetInstalled(id, false)));
    }

    private FrameworkElement FeaturesPage()
    {
        var list = new StackPanel();
        var search = new TextBox { Text = _filter, MinWidth = 260, HorizontalAlignment = HorizontalAlignment.Left };
        search.TextChanged += (_, _) => { _filter = search.Text; Fill(list); };
        Fill(list);
        return Ui.Stack(
            Ui.Heading("Features"),
            Ui.Muted("Install only what you use. Removed features stop running completely; their settings are kept if you add them back."),
            Ui.Spacer(12),
            Ui.Horizontal(Ui.Label("Search  "), search),
            Ui.Spacer(8),
            list);
    }

    private void Fill(StackPanel list)
    {
        list.Children.Clear();
        var q = _filter.Trim();
        foreach (var group in FeatureCatalog.All.GroupBy(f => f.Group))
        {
            var rows = new StackPanel();
            foreach (var f in group.OrderByDescending(f => f.Available && _host.CanRun(f.Id)).Where(f => q.Length == 0 || f.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || f.Summary.Contains(q, StringComparison.OrdinalIgnoreCase)))
                rows.Children.Add(FeatureRow(f));
            if (rows.Children.Count == 0) continue;
            list.Children.Add(Ui.Card(rows, FeatureCatalog.GroupTitle(group.Key)));
        }
    }

    private FrameworkElement FeatureRow(FeatureDescriptor f)
    {
        bool runnable = f.Available && _host.CanRun(f.Id);
        var installed = _settings.IsInstalled(f.Id) && runnable;
        var check = new CheckBox { IsChecked = installed, IsEnabled = runnable, VerticalAlignment = VerticalAlignment.Center };
        check.Checked += (_, _) => _host.SetInstalled(f.Id, true);
        check.Unchecked += (_, _) => _host.SetInstalled(f.Id, false);
        var text = Ui.Stack(
            Ui.Horizontal(Ui.Label(f.Name, bold: true),
                runnable ? null : Badge("Coming soon"),
                _host.HasFailed(f.Id) ? Badge("Failed to start — see log") : null),
            Ui.Muted(f.Summary));
        text.Opacity = runnable ? 1 : 0.6;
        var row = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
        DockPanel.SetDock(check, Dock.Left);
        row.Children.Add(check);
        row.Children.Add(text);
        return row;
    }

    private static Border Badge(string text)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(8, 0, 0, 0),
            Child = Ui.Muted(text), VerticalAlignment = VerticalAlignment.Center,
        };
        b.SetResourceReference(Border.BackgroundProperty, Theme.Hover);
        ((TextBlock)b.Child).Margin = new Thickness(0);
        return b;
    }

    private FrameworkElement GeneralPage()
    {
        var startup = Ui.Toggle("Start when I sign in", StartupRegistration.IsEnabled, on =>
        {
            try { StartupRegistration.Set(on); }
            catch (Exception ex) { Log.Error("Startup registration failed", ex); MessageBox.Show(this, ex.Message, AppInfo.Name); }
        });

        var dataCard = Ui.Card(Ui.Stack(
            Ui.Label(_settings.FilePath),
            Ui.Muted($"Put an empty file named {SettingsStore.PortableMarker} next to {AppInfo.Name}.exe to keep settings in a 'data' folder beside the app (portable mode)."),
            Ui.Spacer(),
            Ui.Wrap(
                Ui.Button("Open folder", () => Process.Start("explorer.exe", $"\"{_settings.Directory}\"")),
                Ui.Button("Export…", Export),
                Ui.Button("Import…", Import),
                Ui.Button("Open log", () => { if (Log.FilePath is { } p && File.Exists(p)) Process.Start(new ProcessStartInfo(p) { UseShellExecute = true }); }))), "Settings file");

        return Ui.Stack(
            Ui.Heading("General"),
            Ui.Card(startup, "Startup"),
            Ui.Card(PanelEditor(), "Tray panel (show, hide and order cards)"),
            dataCard,
            Ui.Card(Ui.Stack(
                Ui.Label($"{AppInfo.Name} {AppInfo.Version}"),
                Ui.Muted("Free and open source under GPL-3.0-or-later. A Windows take on the ideas of the macOS app Vorssaint; not affiliated with it."),
                Ui.Muted("Local-first: no account, no telemetry.")), "About"));
    }

    private FrameworkElement PanelEditor()
    {
        var list = new StackPanel();
        void Fill()
        {
            list.Children.Clear();
            var layout = _settings.Section<PanelSettings>(PanelSettings.Key);
            var ids = layout.Sort(_host.Running.Select(m => m.Id)).ToList();
            for (int i = 0; i < ids.Count; i++)
            {
                var id = ids[i];
                int index = i;
                var show = new CheckBox { IsChecked = !layout.Hidden.Contains(id), Content = FeatureCatalog.Find(id)?.Name ?? id, VerticalAlignment = VerticalAlignment.Center };
                show.Checked += (_, _) => { layout.Hidden.Remove(id); Saved(); };
                show.Unchecked += (_, _) => { if (!layout.Hidden.Contains(id)) layout.Hidden.Add(id); Saved(); };
                void Move(int delta)
                {
                    int t = index + delta;
                    if (t < 0 || t >= ids.Count) return;
                    (ids[index], ids[t]) = (ids[t], ids[index]);
                    layout.Order = ids.ToList();
                    Saved();
                    Fill();
                }
                var buttons = Ui.Horizontal(Ui.Button("↑", () => Move(-1)), Ui.Button("↓", () => Move(+1)));
                var row = new DockPanel();
                DockPanel.SetDock(buttons, Dock.Right);
                row.Children.Add(buttons);
                row.Children.Add(show);
                list.Children.Add(row);
            }
        }
        Fill();
        return Ui.Stack(Ui.Muted("Hiding a card keeps the feature running; it just isn't shown in the panel."), Ui.Spacer(6), list,
            Ui.Button("Reset to default", () => { var l = _settings.Section<PanelSettings>(PanelSettings.Key); l.Order = []; l.Hidden = [.. PanelSettings.DefaultHidden]; Saved(); Fill(); }));
    }

    private void Saved()
    {
        _settings.Save();
        ((App)Application.Current).PanelChanged();
    }

    private void Export()
    {
        var dlg = new SaveFileDialog { FileName = $"{AppInfo.Name}-settings.json", Filter = "JSON|*.json" };
        if (dlg.ShowDialog(this) != true) return;
        File.WriteAllText(dlg.FileName, _settings.Export());
    }

    private void Import()
    {
        var dlg = new OpenFileDialog { Filter = "JSON|*.json" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            _host.StopAll();
            _settings.Import(File.ReadAllText(dlg.FileName));
            _host.Sync();
            MessageBox.Show(this, "Settings imported.", AppInfo.Name);
        }
        catch (Exception ex)
        {
            Log.Error("Import failed", ex);
            _host.Sync();
            MessageBox.Show(this, "That file isn't a valid settings export.\n\n" + ex.Message, AppInfo.Name);
        }
    }
}
