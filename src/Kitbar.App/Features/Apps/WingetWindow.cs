// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Kitbar.Core.Packages;

namespace Kitbar.App.Features.Apps;

/// <summary>A package in one of the window's lists, with a checkbox and a status cell.</summary>
public sealed class WingetRow(WingetPackage package) : INotifyPropertyChanged
{
    private bool _selected;
    private string _status = "";

    public WingetPackage Package { get; } = package;
    public string Name => Package.Name;
    public string Id => Package.Id;
    public string Version => Package.Version;
    public string Available => Package.Available ?? "";
    public string Source => Package.Source ?? "";

    public bool Selected { get => _selected; set => Set(ref _selected, value); }
    public string Status { get => _status; set => Set(ref _status, value); }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

/// <summary>
/// "App manager": Updates, Search &amp; install, Installed. Changes go through the module's queue, so this
/// window only shows them and can be closed while they run.
/// </summary>
public sealed class WingetWindow : Window
{
    public enum Tab { Updates, Search, Installed }

    private static WingetWindow? _instance;

    private readonly WingetModule _module;
    private readonly TabControl _tabs = new();

    // Updates
    private readonly ListView _updateList = new() { SelectionMode = SelectionMode.Extended };
    private readonly TextBlock _updateInfo = Ui.Muted("");
    private readonly Button _checkButton;
    private List<WingetRow> _updateRows = [];
    private (DateTime?, string)? _shownUpdates;

    // Search
    private readonly TextBox _searchBox = new() { MinWidth = 280 };
    private readonly ListView _searchList = new() { SelectionMode = SelectionMode.Extended };
    private readonly TextBlock _searchInfo = Ui.Muted("Search winget and the Microsoft Store by name, Id or tag.");
    private List<WingetRow> _searchRows = [];
    private CancellationTokenSource? _searchCts;

    // Installed
    private readonly TextBox _installedFilter = new() { MinWidth = 280 };
    private readonly ListView _installedList = new() { SelectionMode = SelectionMode.Extended };
    private readonly TextBlock _installedInfo = Ui.Muted("");
    private List<WingetRow> _installedRows = [];
    private bool _installedLoaded;
    private CancellationTokenSource? _installedCts;

    // Activity
    private readonly TextBlock _activity = Ui.Label("", bold: true);
    private readonly TextBlock _activityLine = Ui.Muted("");
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, Height = 4, Margin = new Thickness(0, 6, 0, 6) };
    private readonly Button _stopButton;
    private readonly Button _cancelQueuedButton;
    private readonly Expander _logExpander = new() { Header = "Details" };
    private readonly TextBox _log = new()
    {
        IsReadOnly = true, Height = 150, TextWrapping = TextWrapping.NoWrap, FontFamily = new System.Windows.Media.FontFamily("Consolas"),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
    };

    public static void Open(WingetModule module, Tab tab = Tab.Updates)
    {
        if (_instance is not null && _instance._module != module) _instance.Close();
        _instance ??= new WingetWindow(module);
        _instance._tabs.SelectedIndex = (int)tab;
        _instance.Show();
        if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
        _instance.Activate();
        if (tab == Tab.Search) _instance._searchBox.Focus();
    }

    public static void CloseIfOpen() => _instance?.Close();

    private WingetWindow(WingetModule module)
    {
        _module = module;
        Title = "App manager";
        Width = 1000;
        Height = 660;
        MinWidth = 640;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/kitbar.ico"));
        Ui.ApplyWindowBackground(this);

        _checkButton = Ui.Button("Check now", () => _ = _module.CheckAsync(announce: false));
        _stopButton = Ui.Button("Stop", StopCurrent);
        _cancelQueuedButton = Ui.Button("Cancel queued", () => _module.Queue.CancelQueued());

        _updateList.View = Grid(withCheckbox: true, ("Name", "Name", 230), ("Id", "Id", 210), ("Version", "Version", 100),
            ("Available", "Available", 100), ("Source", "Source", 70), ("Status", "Status", 220));
        _searchList.View = Grid(withCheckbox: false, ("Name", "Name", 260), ("Id", "Id", 250), ("Version", "Version", 110),
            ("Source", "Source", 80), ("Status", "Status", 220));
        _installedList.View = Grid(withCheckbox: false, ("Name", "Name", 260), ("Id", "Id", 250), ("Version", "Version", 110),
            ("Available", "Available", 100), ("Source", "Source", 70), ("Status", "Status", 180));

        _tabs.Items.Add(new TabItem { Header = "Updates", Content = UpdatesPage() });
        _tabs.Items.Add(new TabItem { Header = "Search & install", Content = SearchPage() });
        _tabs.Items.Add(new TabItem { Header = "Installed", Content = InstalledPage() });
        _tabs.SelectionChanged += (s, e) =>
        {
            if (e.OriginalSource == _tabs && _tabs.SelectedIndex == (int)Tab.Installed && !_installedLoaded) _ = LoadInstalledAsync();
        };

        Content = WingetClient.IsAvailable ? Layout() : MissingWinget();

        _module.StateChanged += OnStateChanged;
        _module.Queue.Output += OnOutput;
        Closed += (_, _) =>
        {
            _module.StateChanged -= OnStateChanged;
            _module.Queue.Output -= OnOutput;
            _searchCts?.Cancel();
            _installedCts?.Cancel();
            _instance = null;
        };
        Loaded += (_, _) =>
        {
            OnStateChanged();
            if (WingetClient.IsAvailable && _module.LastCheck is null && !_module.IsChecking) _ = _module.CheckAsync(announce: false);
        };
    }

    private FrameworkElement Layout()
    {
        _logExpander.Content = _log;
        _logExpander.Expanded += (_, _) => FillLog();
        var activity = Ui.Card(Ui.Stack(
            WithRight(Ui.Stack(_activity, _activityLine), Ui.Horizontal(_stopButton, _cancelQueuedButton)),
            _progress, _logExpander), margin: new Thickness(0, 10, 0, 0));

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(activity, Dock.Bottom);
        root.Children.Add(activity);
        root.Children.Add(_tabs);
        return root;
    }

    private FrameworkElement MissingWinget()
    {
        var page = Ui.Stack(
            Ui.Heading("winget isn't installed"),
            Ui.Label("The app manager uses winget, Microsoft's package manager. It comes with \"App Installer\" from the Microsoft Store " +
                     "(already included in current Windows 10 and 11; it may just need an update)."),
            Ui.Spacer(10),
            Ui.Wrap(
                Ui.Button("Get App Installer", WingetClient.OpenStorePage, accent: true),
                Ui.Button("Check again", async () =>
                {
                    if (await WingetClient.RefreshAsync() is null) return;
                    Content = Layout();
                    OnStateChanged();
                    _ = _module.CheckAsync(announce: false);
                })));
        return new Border { Margin = new Thickness(24), Child = Ui.Card(page) };
    }

    // ---------------------------------------------------------------- pages

    private FrameworkElement UpdatesPage()
    {
        var top = WithRight(_updateInfo, _checkButton);
        top.Margin = new Thickness(0, 10, 0, 8);
        var bar = Ui.Wrap(
            Ui.Button("Update selected", UpdateSelected, accent: true),
            Ui.Button("Update all", () => _module.UpdateAll()),
            Ui.Button("Skip selected", SkipSelected));
        var hint = Ui.Muted("Updates run one at a time, silently. Some installers still ask for administrator permission (a UAC prompt) — " +
                            "approve it to continue. Close an app before updating it if it's running.");
        return Page(top, _updateList, Ui.Stack(bar, hint));
    }

    private FrameworkElement SearchPage()
    {
        var top = new DockPanel { Margin = new Thickness(0, 10, 0, 8) };
        var go = Ui.Button("Search", () => _ = SearchAsync(), accent: true);
        go.Margin = new Thickness(8, 0, 0, 0);
        _searchBox.ToolTip = "App name, Id or tag, then Enter";
        _searchBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) _ = SearchAsync(); };
        var label = Ui.Label("Find  ");
        DockPanel.SetDock(label, Dock.Left);
        DockPanel.SetDock(go, Dock.Right);
        top.Children.Add(label);
        top.Children.Add(go);
        top.Children.Add(_searchBox);
        var bar = Ui.Wrap(Ui.Button("Install", InstallSelected, accent: true));
        return Page(Ui.Stack(top, _searchInfo), _searchList,
            Ui.Stack(bar, Ui.Muted("Installs silently from winget or the Microsoft Store. Some installers ask for administrator permission (UAC).")));
    }

    private FrameworkElement InstalledPage()
    {
        var top = new DockPanel { Margin = new Thickness(0, 10, 0, 8) };
        var label = Ui.Label("Filter  ");
        DockPanel.SetDock(label, Dock.Left);
        top.Children.Add(label);
        _installedFilter.ToolTip = "Name, Id or source";
        _installedFilter.HorizontalAlignment = HorizontalAlignment.Left;
        _installedFilter.TextChanged += (_, _) => FilterInstalled();
        top.Children.Add(_installedFilter);
        var bar = Ui.Wrap(
            Ui.Button("Uninstall", UninstallSelected),
            Ui.Button("Update", () => Enqueue(WingetJobKind.Upgrade, Selected(_installedList).Where(r => r.Package.Available is not null))),
            Ui.Button("Refresh", () => _ = LoadInstalledAsync()));
        return Page(Ui.Stack(top, _installedInfo), _installedList,
            Ui.Stack(bar, Ui.Muted("Includes apps winget didn't install. Uninstalling may open the app's own uninstaller or a UAC prompt.")));
    }

    private static DockPanel Page(UIElement top, ListView list, UIElement bottom)
    {
        if (bottom is FrameworkElement fe) fe.Margin = new Thickness(0, 8, 0, 0);
        var page = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        page.Children.Add(top);
        page.Children.Add(bottom);
        page.Children.Add(list);
        return page;
    }

    private static DockPanel WithRight(UIElement left, UIElement right)
    {
        var d = new DockPanel();
        DockPanel.SetDock(right, Dock.Right);
        if (right is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Top;
        d.Children.Add(right);
        d.Children.Add(left);
        return d;
    }

    private GridView Grid(bool withCheckbox, params (string Header, string Path, double Width)[] cols)
    {
        var g = new GridView();
        if (withCheckbox)
        {
            var all = new CheckBox { ToolTip = "Select all", IsChecked = true, Margin = new Thickness(4, 0, 0, 0) };
            all.Click += (_, _) => { foreach (var r in _updateRows) r.Selected = all.IsChecked == true; };
            var box = new FrameworkElementFactory(typeof(CheckBox));
            box.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
                new Binding(nameof(WingetRow.Selected)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
            g.Columns.Add(new GridViewColumn { Header = all, Width = 40, CellTemplate = new DataTemplate { VisualTree = box } });
        }
        foreach (var c in cols) g.Columns.Add(new GridViewColumn { Header = c.Header, DisplayMemberBinding = new Binding(c.Path), Width = c.Width });
        return g;
    }

    private static List<WingetRow> Selected(ListView list) => list.SelectedItems.Cast<WingetRow>().ToList();

    // ---------------------------------------------------------------- state

    private void OnStateChanged()
    {
        if (!WingetClient.IsAvailable) return;
        SyncUpdateRows();
        foreach (var r in _updateRows.Concat(_searchRows).Concat(_installedRows)) r.Status = StatusFor(r);

        var queue = _module.Queue;
        bool busy = queue.Current is not null;
        _activity.Text = busy || _module.IsChecking ? _module.Summary() : IdleText();
        _activityLine.Text = queue.Current?.Message ?? "";
        _activityLine.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _progress.Visibility = busy || _module.IsChecking ? Visibility.Visible : Visibility.Collapsed;
        _stopButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _cancelQueuedButton.Visibility = queue.QueuedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        _checkButton.IsEnabled = !_module.IsChecking;
        if (_logExpander.IsExpanded) FillLog();
    }

    private string IdleText()
    {
        var jobs = _module.Queue.Jobs;
        if (jobs.Count == 0) return "Nothing running";
        int done = jobs.Count(j => j.State == WingetJobState.Done), failed = jobs.Count(j => j.State == WingetJobState.Failed);
        return failed > 0 ? $"Finished: {done} succeeded, {failed} failed (see Status)" : $"Finished: {done} succeeded";
    }

    private void OnOutput(WingetJob job, string line)
    {
        _activityLine.Text = line;
        if (_logExpander.IsExpanded && !line.Contains('█') && !line.Contains('▒'))
        {
            _log.AppendText(line + Environment.NewLine);
            _log.ScrollToEnd();
        }
    }

    private void FillLog()
    {
        _log.Text = string.Join(Environment.NewLine, _module.Queue.LogLines);
        _log.ScrollToEnd();
    }

    private string StatusFor(WingetRow row)
    {
        if (_module.Queue.Latest(row.Id) is { } job) return job.StatusText;
        if (row.Package.ExplicitOnly) return "Pinned in winget; select to update anyway";
        return "";
    }

    /// <summary>Rebuilds the update rows after a check (or a skip-list change), keeping checkboxes.</summary>
    private void SyncUpdateRows()
    {
        var excluded = string.Join('|', _module.Excluded);
        var key = (_module.LastCheck, excluded);
        if (_shownUpdates == key && _updateRows.Count > 0) { UpdateInfo(); return; }
        _shownUpdates = key;
        var old = _updateRows.ToDictionary(r => r.Id, r => r.Selected, StringComparer.OrdinalIgnoreCase);
        _updateRows = _module.AllUpdates.Where(p => !_module.IsExcluded(p.Id))
            .Select(p => new WingetRow(p) { Selected = old.TryGetValue(p.Id, out var s) ? s : !p.ExplicitOnly })
            .ToList();
        _updateList.ItemsSource = _updateRows;
        UpdateInfo();
    }

    private void UpdateInfo()
    {
        if (_module.IsChecking && _updateRows.Count == 0) { _updateInfo.Text = "Checking for updates…"; return; }
        if (_module.CheckError is { } err) { _updateInfo.Text = "Couldn't check for updates: " + err; return; }
        if (_module.LastCheck is not { } t) { _updateInfo.Text = "Not checked yet."; return; }
        int skipped = _module.AllUpdates.Count(p => _module.IsExcluded(p.Id));
        int n = _module.ActionableUpdates.Count;
        _updateInfo.Text = (n == 0 ? "All apps are up to date" : n == 1 ? "1 update available" : $"{n} updates available") +
                           (skipped > 0 ? $" · {skipped} skipped (see settings)" : "") +
                           (_module.IncludeUnknown ? " · including unknown versions" : "") +
                           $" · checked {t:t}" + (_module.IsChecking ? " · checking again…" : "");
    }

    // ---------------------------------------------------------------- actions

    private void Enqueue(WingetJobKind kind, IEnumerable<WingetRow> rows)
    {
        var list = rows.ToList();
        var cut = list.Where(r => r.Package.IdTruncated).ToList();
        if (cut.Count > 0)
        {
            MessageBox.Show(this, string.Join("\n\n", cut.Select(r => WingetClient.TruncatedIdMessage(r.Name))), AppInfo.Name,
                MessageBoxButton.OK, MessageBoxImage.Information);
            list = list.Except(cut).ToList();
        }
        if (list.Count == 0) return;
        _module.Enqueue(kind, list.Select(r => r.Package));
    }

    private void UpdateSelected()
    {
        var rows = _updateRows.Where(r => r.Selected).ToList();
        if (rows.Count == 0) rows = Selected(_updateList);
        if (rows.Count == 0) { MessageBox.Show(this, "Tick the apps you want to update.", AppInfo.Name); return; }
        Enqueue(WingetJobKind.Upgrade, rows);
    }

    private void SkipSelected()
    {
        var rows = _updateRows.Where(r => r.Selected).ToList();
        if (rows.Count == 0) rows = Selected(_updateList);
        if (rows.Count == 0) return;
        if (MessageBox.Show(this, $"Stop offering updates for {Names(rows)}?\nYou can undo this in the App manager settings.",
                AppInfo.Name, MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        foreach (var r in rows) _module.SetExcluded(r.Id, true);
    }

    private void InstallSelected()
    {
        var rows = Selected(_searchList);
        if (rows.Count == 0) { MessageBox.Show(this, "Select an app in the results first.", AppInfo.Name); return; }
        Enqueue(WingetJobKind.Install, rows);
    }

    private void UninstallSelected()
    {
        var rows = Selected(_installedList);
        if (rows.Count == 0) return;
        if (MessageBox.Show(this, $"Uninstall {Names(rows)}?\n\nThe app's own uninstaller may open or ask for administrator permission.",
                AppInfo.Name, MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        Enqueue(WingetJobKind.Uninstall, rows);
    }

    private void StopCurrent()
    {
        if (_module.Queue.Current is not { } job) return;
        if (MessageBox.Show(this, $"Stop {job.Verb.ToLowerInvariant()} {job.Package.Name}?\n\nStopping an installer midway can leave the app half-installed.",
                AppInfo.Name, MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        _module.Queue.StopCurrent();
    }

    private static string Names(List<WingetRow> rows) =>
        rows.Count <= 5 ? string.Join(", ", rows.Select(r => r.Name)) : string.Join(", ", rows.Take(5).Select(r => r.Name)) + $" and {rows.Count - 5} more";

    private async Task SearchAsync()
    {
        var q = _searchBox.Text.Trim();
        if (q.Length == 0) return;
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        _searchInfo.Text = $"Searching for \"{q}\"…";
        try
        {
            var found = await Task.Run(() => WingetClient.SearchAsync(q, cts.Token));
            if (cts.IsCancellationRequested) return;
            _searchRows = found.Select(p => new WingetRow(p)).ToList();
            foreach (var r in _searchRows) r.Status = StatusFor(r);
            _searchList.ItemsSource = _searchRows;
            _searchInfo.Text = found.Count switch { 0 => $"No apps found for \"{q}\".", 1 => "1 app found.", var n => $"{n} apps found." };
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error("winget search failed", ex);
            if (!cts.IsCancellationRequested) _searchInfo.Text = "Search failed: " + ex.Message;
        }
    }

    private async Task LoadInstalledAsync()
    {
        _installedLoaded = true;
        _installedCts?.Cancel();
        var cts = _installedCts = new CancellationTokenSource();
        _installedInfo.Text = "Reading installed apps (this can take a few seconds)…";
        try
        {
            var found = await Task.Run(() => WingetClient.ListInstalledAsync(cts.Token));
            if (cts.IsCancellationRequested) return;
            _installedRows = found.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Select(p => new WingetRow(p)).ToList();
            foreach (var r in _installedRows) r.Status = StatusFor(r);
            FilterInstalled();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error("winget list failed", ex);
            if (!cts.IsCancellationRequested) _installedInfo.Text = "Couldn't read installed apps: " + ex.Message;
        }
    }

    private void FilterInstalled()
    {
        var q = _installedFilter.Text.Trim();
        var shown = q.Length == 0 ? _installedRows : _installedRows.Where(r =>
            r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Id.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            r.Source.Equals(q, StringComparison.OrdinalIgnoreCase)).ToList();
        _installedList.ItemsSource = shown;
        if (_installedRows.Count > 0)
            _installedInfo.Text = (shown.Count == _installedRows.Count ? $"{_installedRows.Count} apps" : $"{shown.Count} of {_installedRows.Count} apps") +
                                  $" · {_installedRows.Count(r => r.Package.Available is not null)} with updates";
    }
}
