// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using Kitbar.App.Features.MediaTools;
using Kitbar.App.UI;
using Kitbar.Core.Monitor;

namespace Kitbar.App.Features.Apps;

/// <summary>Checklist of leftovers with sizes. Only ticked rows are removed, after a confirmation.</summary>
internal sealed class UninstallerLeftoversWindow : Window
{
    private readonly List<Leftover> _items;
    private readonly string _backupDir;
    private readonly ListView _list = new() { SelectionMode = SelectionMode.Single };
    private readonly TextBlock _summary = Ui.Label("", bold: true);
    private readonly JobPanel _job = new();
    private readonly Button _remove;
    private readonly CancellationTokenSource _sizes = new();

    public UninstallerLeftoversWindow(InstalledApp app, List<Leftover> items, bool stillInstalled, string backupDir)
    {
        _items = items;
        _backupDir = backupDir;
        Title = $"Leftovers of {app.Name}";
        Width = 940;
        Height = 560;
        MinWidth = 600;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/kitbar.ico"));
        Ui.ApplyWindowBackground(this);

        var grid = new GridView();
        grid.Columns.Add(new GridViewColumn { Header = "", CellTemplate = CheckTemplate(), Width = 36 });
        grid.Columns.Add(new GridViewColumn { Header = "Kind", DisplayMemberBinding = new Binding(nameof(Leftover.KindText)), Width = 100 });
        grid.Columns.Add(new GridViewColumn { Header = "Location", DisplayMemberBinding = new Binding(nameof(Leftover.Path)), Width = 380 });
        grid.Columns.Add(new GridViewColumn { Header = "Size", DisplayMemberBinding = new Binding(nameof(Leftover.SizeText)), Width = 80 });
        grid.Columns.Add(new GridViewColumn { Header = "Why it's listed", DisplayMemberBinding = new Binding(nameof(Leftover.Reason)), Width = 230 });
        grid.Columns.Add(new GridViewColumn { Header = "Result", DisplayMemberBinding = new Binding(nameof(Leftover.Status)), Width = 200 });
        _list.View = grid;
        _list.ItemsSource = _items;
        foreach (var i in _items) i.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(Leftover.IsChecked) or nameof(Leftover.Size)) UpdateSummary(); };

        var intro = Ui.Stack(
            Ui.Heading($"{app.Name}: what's left behind"),
            Ui.Muted("Review each row. Only ticked items are removed. Folders and shortcuts go to the Recycle Bin, so you can restore them; " +
                     $"registry keys are exported to a .reg backup first ({backupDir})."));
        if (stillInstalled)
        {
            var warn = Ui.Label($"{app.Name} still appears to be installed (the uninstaller may have been cancelled). These are probably still in use — nothing is ticked.");
            warn.SetResourceReference(TextBlock.ForegroundProperty, Theme.Accent);
            warn.Margin = new Thickness(0, 6, 0, 0);
            intro.Children.Add(warn);
        }
        intro.Margin = new Thickness(0, 0, 0, 10);

        _remove = Ui.Button("Remove selected…", () => _ = RemoveAsync(), accent: true);
        var footer = Ui.Stack(_job, _summary, Ui.Spacer(6), Ui.Wrap(_remove,
            Ui.Button("Untick all", () => SetAll(false)),
            Ui.Button("Open location", OpenSelected), Ui.Button("Close", Close)));
        footer.Margin = new Thickness(0, 8, 0, 0);
        _job.BusyChanged += busy => _remove.IsEnabled = !busy;

        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(intro, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(intro);
        root.Children.Add(footer);
        root.Children.Add(_list);
        Content = root;

        Loaded += (_, _) => _ = MeasureAsync();
        Closing += (_, e) => { if (_job.IsBusy) { e.Cancel = true; Osd.Show("Still removing — please wait"); } };
        Closed += (_, _) => _sizes.Cancel();
        UpdateSummary();
    }

    /// <summary>Confirmation that lists every item to be removed (scrollable), not just the first few.</summary>
    private bool ConfirmAll(List<Leftover> chosen, string note)
    {
        var list = new ListBox { MaxHeight = 320, MinWidth = 560 };
        foreach (var i in chosen)
            list.Items.Add($"{i.KindText}:  {i.Path}" + (i.Size is > 0 ? $"   ({Units.Bytes(i.Size.Value)})" : ""));
        var d = new Window
        {
            Title = "Remove leftovers", Owner = this, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Icon = Icon, ShowInTaskbar = false,
        };
        Ui.ApplyWindowBackground(d);
        var ok = Ui.Button("Remove", () => d.DialogResult = true, accent: true);
        var cancel = Ui.Button("Cancel", () => d.DialogResult = false);
        cancel.IsCancel = true;
        cancel.IsDefault = true;
        var body = Ui.Stack(
            Ui.Heading($"Remove {chosen.Count} item{(chosen.Count == 1 ? "" : "s")} ({Units.Bytes(chosen.Sum(i => i.Size ?? 0))})?", 18),
            list, Ui.Spacer(8), Ui.Muted(note), Ui.Spacer(12), Ui.Wrap(ok, cancel));
        body.Margin = new Thickness(20);
        body.MaxWidth = 760;
        d.Content = body;
        return d.ShowDialog() == true;
    }

    private static DataTemplate CheckTemplate()
    {
        var f = new FrameworkElementFactory(typeof(CheckBox));
        f.SetBinding(ToggleButtonIsChecked, new Binding(nameof(Leftover.IsChecked)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        f.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        return new DataTemplate { VisualTree = f };
    }

    private static readonly DependencyProperty ToggleButtonIsChecked = System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty;

    private void SetAll(bool on) { foreach (var i in _items.Where(i => i.Status.Length == 0)) i.IsChecked = on; }

    private void UpdateSummary()
    {
        var chosen = _items.Where(i => i.IsChecked).ToList();
        var bytes = chosen.Sum(i => i.Size ?? 0);
        _summary.Text = chosen.Count == 0 ? $"{_items.Count} leftovers found. Nothing ticked." : $"{chosen.Count} ticked · {Units.Bytes(bytes)}";
        _remove.IsEnabled = chosen.Count > 0 && !_job.IsBusy;
    }

    private async Task MeasureAsync()
    {
        var token = _sizes.Token;
        await Task.Run(() =>
        {
            foreach (var i in _items)
            {
                if (token.IsCancellationRequested) return;
                if (i.Kind == LeftoverKind.RegistryKey) continue;
                long size;
                try { size = File.Exists(i.Path) ? new FileInfo(i.Path).Length : CleanupFs.Size(i.Path, token).Bytes; }
                catch (OperationCanceledException) { return; }
                catch (Exception) { size = 0; }
                Dispatcher.BeginInvoke(() => i.Size = size);
            }
        }, token).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    private void OpenSelected()
    {
        if (_list.SelectedItem is not Leftover l || l.Kind == LeftoverKind.RegistryKey) return;
        MediaFiles.ShowInFolder(l.Path);
    }

    private async Task RemoveAsync()
    {
        var chosen = _items.Where(i => i.IsChecked && i.Status.Length == 0).ToList();
        if (chosen.Count == 0) return;
        var files = chosen.Count(i => i.Kind != LeftoverKind.RegistryKey);
        var keys = chosen.Count - files;
        var note = (files > 0 ? "Folders and shortcuts are moved to the Recycle Bin. Anything the Recycle Bin can't take is left in place.\n" : "") +
                   (keys > 0 ? $"Registry keys are backed up to {_backupDir} and then deleted.\n" : "") +
                   "Items that are in use are skipped.";
        if (!ConfirmAll(chosen, note)) return;

        LeftoverRemover.Outcome? outcome = null;
        await _job.RunAsync("Removing…", job =>
        {
            outcome = LeftoverRemover.Remove(chosen, _backupDir, job.Status, job.Token);
            return Task.FromResult<string?>(null);
        });
        foreach (var i in chosen) i.IsChecked = false;
        if (outcome is { } o)
            _job.Show($"{o.Removed} removed" + (o.Skipped > 0 ? $" · {o.Skipped} skipped (in use or needs administrator)" : "") +
                      (o.Failed > 0 ? $" · {o.Failed} not removed (see the Result column)" : "") +
                      (o.BackupFolder is not null ? $" · registry backups in {o.BackupFolder}" : ""));
        UpdateSummary();
    }
}
