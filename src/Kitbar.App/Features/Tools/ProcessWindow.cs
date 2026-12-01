// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Kitbar.App.Services;
using Kitbar.App.UI;

namespace Kitbar.App.Features.Tools;

public sealed record ProcessRow(int Pid, string Name, long MemoryMb, string Title, string? Path);
public sealed record PortRow(string Protocol, string Address, int Port, int Pid, string Process);

/// <summary>One window, two tabs: running processes and listening ports. Both can end the owning process.</summary>
public sealed class ProcessWindow : Window
{
    private static ProcessWindow? _instance;

    private readonly TabControl _tabs = new();
    private readonly TextBox _procSearch = new() { MinWidth = 240 };
    private readonly ListView _procList = new() { SelectionMode = SelectionMode.Extended };
    private readonly TextBox _portSearch = new() { MinWidth = 240 };
    private readonly ListView _portList = new() { SelectionMode = SelectionMode.Extended };
    private readonly TextBlock _status = Ui.Muted("");
    private List<ProcessRow> _processes = [];
    private List<PortRow> _ports = [];

    public static void Open(bool ports, string? filter = null)
    {
        _instance ??= new ProcessWindow();
        _instance._tabs.SelectedIndex = ports ? 1 : 0;
        if (filter is not null) (ports ? _instance._portSearch : _instance._procSearch).Text = filter;
        _instance.Show();
        if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
        _instance.Activate();
        _ = _instance.RefreshAsync();
    }

    public static void CloseIfOpen() => _instance?.Close();

    private ProcessWindow()
    {
        Title = "Processes & ports";
        Width = 860;
        Height = 600;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/kitbar.ico"));
        Ui.ApplyWindowBackground(this);

        _procList.View = Grid(("Name", "Name", 220), ("PID", "Pid", 80), ("Memory (MB)", "MemoryMb", 110), ("Window", "Title", 360));
        _portList.View = Grid(("Protocol", "Protocol", 80), ("Address", "Address", 200), ("Port", "Port", 80), ("PID", "Pid", 80), ("Process", "Process", 260));

        _tabs.Items.Add(new TabItem
        {
            Header = "Processes",
            Content = Page(_procSearch, "Search by name, PID or window title", _procList,
                Ui.Button("End", () => EndSelected(tree: false)),
                Ui.Button("End tree", () => EndSelected(tree: true)),
                Ui.Button("Restart", RestartSelected),
                Ui.Button("Refresh", () => _ = RefreshAsync())),
        });
        _tabs.Items.Add(new TabItem
        {
            Header = "Ports",
            Content = Page(_portSearch, "Search by port, process or PID", _portList,
                Ui.Button("End process", () => EndSelected(tree: false)),
                Ui.Button("Refresh", () => _ = RefreshAsync())),
        });

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(_status);
        root.Children.Add(_tabs);
        Content = root;

        _procSearch.TextChanged += (_, _) => Filter();
        _portSearch.TextChanged += (_, _) => Filter();
        Closed += (_, _) => _instance = null;
    }

    private static GridView Grid(params (string Header, string Path, double Width)[] cols)
    {
        var g = new GridView();
        foreach (var c in cols) g.Columns.Add(new GridViewColumn { Header = c.Header, DisplayMemberBinding = new Binding(c.Path), Width = c.Width });
        return g;
    }

    private static FrameworkElement Page(TextBox search, string hint, ListView list, params Button[] buttons)
    {
        var top = new DockPanel { Margin = new Thickness(0, 10, 0, 8) };
        var label = Ui.Label("Search  ");
        DockPanel.SetDock(label, Dock.Left);
        top.Children.Add(label);
        search.ToolTip = hint;
        search.HorizontalAlignment = HorizontalAlignment.Left;
        top.Children.Add(search);
        var bar = Ui.Wrap(buttons);
        bar.Margin = new Thickness(0, 8, 0, 4);
        var page = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bar, Dock.Bottom);
        page.Children.Add(top);
        page.Children.Add(bar);
        page.Children.Add(list);
        return page;
    }

    private async Task RefreshAsync()
    {
        _status.Text = "Loading…";
        try
        {
            (_processes, _ports) = await Task.Run(() =>
            {
                var procs = new List<ProcessRow>();
                var names = new Dictionary<int, string>();
                foreach (var p in Process.GetProcesses())
                {
                    using (p)
                    {
                        names[p.Id] = p.ProcessName;
                        long mem = 0; string title = ""; string? path = null;
                        try { mem = p.WorkingSet64 / (1024 * 1024); title = p.MainWindowTitle; } catch (Exception) { }
                        try { path = p.MainModule?.FileName; } catch (Exception) { }
                        procs.Add(new ProcessRow(p.Id, p.ProcessName, mem, title, path));
                    }
                }
                var ports = PortTable.Read()
                    .Select(x => new PortRow(x.Protocol, x.Address, x.Port, x.Pid, names.GetValueOrDefault(x.Pid, x.Pid == 4 ? "System" : "?")))
                    .ToList();
                return (procs.OrderByDescending(p => p.MemoryMb).ToList(), ports);
            });
            Filter();
            _status.Text = $"{_processes.Count} processes · {_ports.Count} ports · updated {DateTime.Now:HH:mm:ss}";
        }
        catch (Exception ex)
        {
            Log.Error("Process refresh failed", ex);
            _status.Text = "Couldn't read processes: " + ex.Message;
        }
    }

    private void Filter()
    {
        var q = _procSearch.Text.Trim();
        _procList.ItemsSource = q.Length == 0 ? _processes : _processes.Where(p =>
            p.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || p.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || p.Pid.ToString() == q).ToList();
        var pq = _portSearch.Text.Trim();
        _portList.ItemsSource = pq.Length == 0 ? _ports : _ports.Where(p =>
            p.Port.ToString() == pq || p.Pid.ToString() == pq || p.Process.Contains(pq, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private List<(int Pid, string Name)> Selected() => _tabs.SelectedIndex == 0
        ? _procList.SelectedItems.Cast<ProcessRow>().Select(p => (p.Pid, p.Name)).ToList()
        : _portList.SelectedItems.Cast<PortRow>().Select(p => (p.Pid, p.Process)).Distinct().ToList();

    private void EndSelected(bool tree)
    {
        var targets = Selected();
        if (targets.Count == 0) return;
        if (targets.Any(t => t.Pid is 0 or 4 || t.Pid == Environment.ProcessId))
        {
            MessageBox.Show(this, "System processes and this app can't be ended from here.", AppInfo.Name);
            return;
        }
        var names = string.Join(", ", targets.Select(t => $"{t.Name} ({t.Pid})"));
        if (MessageBox.Show(this, $"End {names}{(tree ? " and everything it started" : "")}?\nUnsaved work in it will be lost.",
                AppInfo.Name, MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        var errors = new List<string>();
        foreach (var t in targets)
        {
            try { using var p = Process.GetProcessById(t.Pid); p.Kill(entireProcessTree: tree); }
            catch (ArgumentException) { } // already gone
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
            {
                errors.Add($"{t.Name}: {ex.Message}");
            }
        }
        if (errors.Count > 0)
            MessageBox.Show(this, "Some processes couldn't be ended (they may need administrator rights):\n\n" + string.Join("\n", errors), AppInfo.Name);
        _ = RefreshAsync();
    }

    private void RestartSelected()
    {
        if (_procList.SelectedItem is not ProcessRow row) return;
        if (row.Path is null) { MessageBox.Show(this, "Can't find where this program lives, so it can't be restarted.", AppInfo.Name); return; }
        EndSelected(tree: false);
        try { Process.Start(new ProcessStartInfo(row.Path) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Restart failed", ex); }
        _ = RefreshAsync();
    }
}
