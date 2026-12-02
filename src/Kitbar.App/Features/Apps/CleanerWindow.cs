// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using Kitbar.App.Features.MediaTools;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Kitbar.Core.Cleanup;
using Kitbar.Core.Monitor;

namespace Kitbar.App.Features.Apps;

/// <summary>Categories with sizes (the preview) → "Clean selected" (confirmation with the total) → results.</summary>
internal sealed class CleanerWindow : Window
{
    private sealed class Row
    {
        public required CleanCategory Category { get; init; }
        public required CheckBox Check { get; init; }
        public required TextBlock Size { get; init; }
        public required TextBlock Where { get; init; }
        public required TextBlock Note { get; init; }
        public required Button Details { get; init; }
        public CleanerScan? Scan { get; set; }
    }

    private readonly CleanerSettings _settings;
    private readonly Action _save;
    private readonly string _dataDir;
    private readonly List<Row> _rows = [];
    private readonly JobPanel _job = new();
    private readonly TextBlock _summary = Ui.Label("", bold: true);
    private readonly TextBlock _result = Ui.Muted("");
    private readonly Button _clean;
    private readonly Button _rescan;
    private bool _cleaning;

    public CleanerWindow(CleanerSettings settings, Action save, string dataDir)
    {
        _settings = settings;
        _save = save;
        _dataDir = dataDir;
        Title = "Cleaner";
        Width = 640;
        Height = 720;
        MinWidth = 480;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/kitbar.ico"));
        Ui.ApplyWindowBackground(this);

        var list = new StackPanel();
        foreach (var cat in CleanCategories.All)
        {
            var row = MakeRow(cat);
            _rows.Add(row);
            list.Children.Add(RowView(row));
        }

        _clean = Ui.Button("Clean selected…", () => _ = CleanAsync(), accent: true);
        _rescan = Ui.Button("Scan again", () => _ = ScanAsync());
        _job.BusyChanged += busy => { _clean.IsEnabled = !busy; _rescan.IsEnabled = !busy; foreach (var r in _rows) r.Check.IsEnabled = !busy && r.Scan is { Unavailable: false }; };

        var header = Ui.Stack(
            Ui.Heading("Clean up junk files"),
            Ui.Muted("Scanning only looks. Nothing is removed until you press Clean selected and confirm. " +
                     "Temp and cache files are deleted permanently; your documents, desktop, downloads and pictures are never touched."));
        header.Margin = new Thickness(0, 0, 0, 10);

        var footer = Ui.Stack(_job, _summary, _result, Ui.Spacer(6), Ui.Wrap(_clean, _rescan, Ui.Button("Close", Close)));
        footer.Margin = new Thickness(0, 8, 0, 0);

        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(footer);
        root.Children.Add(Ui.Scroll(list));
        Content = root;

        Loaded += (_, _) => _ = ScanAsync();
        Closing += (_, e) =>
        {
            if (_cleaning) { e.Cancel = true; Osd.Show("Still cleaning — press Cancel first"); return; }
            _job.Cancel();
        };
        UpdateSummary();
    }

    private Row MakeRow(CleanCategory cat)
    {
        var check = new CheckBox
        {
            Content = Ui.Label(cat.Title, bold: true), IsChecked = _settings.Selected.Contains(cat.Id), IsEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var size = Ui.Label("Scanning…");
        size.HorizontalAlignment = HorizontalAlignment.Right;
        var row = new Row
        {
            Category = cat, Check = check, Size = size, Where = Ui.Muted(""), Note = Ui.Muted(""),
            Details = Ui.Button("Show files", () => { }),
        };
        row.Details.Click += (_, _) => ShowFiles(row);
        row.Details.Visibility = Visibility.Collapsed;
        row.Details.Padding = new Thickness(8, 2, 8, 3);
        row.Note.Visibility = Visibility.Collapsed;
        row.Note.SetResourceReference(TextBlock.ForegroundProperty, Theme.Accent);
        check.Checked += (_, _) => Remember(cat.Id, true);
        check.Unchecked += (_, _) => Remember(cat.Id, false);
        return row;
    }

    private static FrameworkElement RowView(Row row)
    {
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(row.Check);
        Grid.SetColumn(row.Size, 1);
        top.Children.Add(row.Size);
        var desc = Ui.Muted(row.Category.Description);
        desc.Margin = new Thickness(22, 2, 0, 0);
        row.Where.Margin = new Thickness(22, 2, 0, 0);
        row.Note.Margin = new Thickness(22, 2, 0, 0);
        row.Details.Margin = new Thickness(22, 6, 0, 0);
        row.Details.HorizontalAlignment = HorizontalAlignment.Left;
        return Ui.Card(Ui.Stack(top, desc, row.Where, row.Note, row.Details), margin: new Thickness(0, 0, 0, 8));
    }

    private void Remember(string id, bool on)
    {
        _settings.Selected.Remove(id);
        if (on) _settings.Selected.Add(id);
        _save();
        UpdateSummary();
    }

    private IEnumerable<Row> Chosen() => _rows.Where(r => r.Check.IsChecked == true && r.Scan is { Unavailable: false } s && s.Count > 0);

    private void UpdateSummary()
    {
        var chosen = Chosen().ToList();
        _summary.Text = chosen.Count == 0 ? "Nothing selected to clean." : $"Selected: {Units.Bytes(chosen.Sum(r => r.Scan!.Bytes))} in {chosen.Count} categor{(chosen.Count == 1 ? "y" : "ies")}";
        _clean.IsEnabled = chosen.Count > 0 && !_job.IsBusy;
    }

    private static string N(long n) => n.ToString("N0", CultureInfo.CurrentCulture);

    private void Render(Row row)
    {
        var s = row.Scan!;
        row.Size.Text = s.Unavailable ? "—" : s.IsRecycleBin ? $"{Units.Bytes(s.Bytes)} · {N(s.Count)} items" : $"{Units.Bytes(s.Bytes)} · {N(s.Count)} files";
        var shown = s.Roots.Take(2).ToList();
        row.Where.Text = s.Roots.Count == 0 ? (s.Unavailable ? "" : "Nothing found on this PC.")
            : string.Join("\n", shown) + (s.Roots.Count > 2 ? $"\n+ {s.Roots.Count - 2} more folders" : "");
        row.Where.ToolTip = s.Roots.Count > 2 ? string.Join("\n", s.Roots) : null;
        row.Note.Text = s.Note ?? "";
        row.Note.Visibility = s.Note is null ? Visibility.Collapsed : Visibility.Visible;
        row.Check.IsEnabled = !s.Unavailable && !_job.IsBusy;
        row.Details.Visibility = !s.IsRecycleBin && s.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task ScanAsync()
    {
        if (_job.IsBusy) return;
        foreach (var r in _rows) { r.Scan = null; r.Size.Text = "Scanning…"; r.Check.IsEnabled = false; r.Details.Visibility = Visibility.Collapsed; }
        UpdateSummary();
        var age = CleanRules.SafetyAge(_settings.SafetyAgeHours);
        await _job.RunAsync("Scanning…", async job =>
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                var row = _rows[i];
                job.Status($"Scanning {row.Category.Title.ToLowerInvariant()}…");
                var scan = CleanerEngine.Scan(row.Category, age, _dataDir, job.Token);
                await Dispatcher.InvokeAsync(() => { row.Scan = scan; Render(row); UpdateSummary(); });
                job.Progress.Report((i + 1) / (double)_rows.Count);
            }
            var total = _rows.Where(r => r.Scan is { Unavailable: false }).Sum(r => r.Scan!.Bytes);
            return $"Found {Units.Bytes(total)} you could free. Tick what to clean.";
        });
        foreach (var r in _rows.Where(r => r.Scan is null)) r.Size.Text = "Not scanned";
        UpdateSummary();
    }

    private async Task CleanAsync()
    {
        var chosen = Chosen().ToList();
        if (chosen.Count == 0 || _job.IsBusy) return;
        var lines = chosen.Select(r =>
        {
            var s = r.Scan!;
            return s.IsRecycleBin
                ? $"• {r.Category.Title}: {Units.Bytes(s.Bytes)} ({N(s.Count)} items) — permanently deleted"
                : $"• {r.Category.Title}: {Units.Bytes(s.Bytes)} ({N(s.Count)} files)";
        });
        var total = chosen.Sum(r => r.Scan!.Bytes);
        var msg = "Delete these files?\n\n" + string.Join("\n", lines) + $"\n\nTotal: {Units.Bytes(total)}\n\n" +
                  "These are temporary and cache files; they are deleted permanently, not moved to the Recycle Bin. " +
                  "Only the files found by the scan are removed, and files in use are skipped.";
        if (MessageBox.Show(this, msg, "Cleaner", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;

        _settings.LastCleaned = chosen.Select(r => r.Category.Id).ToList();
        _save();
        var scans = chosen.Select(r => r.Scan!).ToList();
        CleanerResult? result = null;
        _cleaning = true;
        try
        {
            await _job.RunAsync("Cleaning…", job =>
            {
                result = CleanerEngine.Clean(scans, job.Progress, job.Status, job.Token);
                return Task.FromResult<string?>("Done.");
            });
        }
        finally { _cleaning = false; }
        if (result is { } r)
        {
            _result.Text = $"Freed {Units.Bytes(r.Freed)} · {N(r.Deleted)} removed" +
                           (r.Skipped > 0 ? $" · {N(r.Skipped)} skipped (in use or protected)" : "") +
                           (r.Errors > 0 ? $" · {N(r.Errors)} errors (see the log)" : "");
            if (chosen.Any(c => c.Category.Id == CleanCategories.Browsers && c.Scan!.Note is not null))
                _result.Text += "\nA browser was running, so some of its cache was in use and stayed.";
        }
        await ScanAsync();
    }

    private void ShowFiles(Row row)
    {
        if (row.Scan is not { } s) return;
        var list = new ListView();
        var grid = new GridView();
        grid.Columns.Add(new GridViewColumn { Header = "Size", DisplayMemberBinding = new Binding("Size"), Width = 90 });
        grid.Columns.Add(new GridViewColumn { Header = "File", DisplayMemberBinding = new Binding("Path"), Width = 620 });
        list.View = grid;
        const int max = 5000;
        list.ItemsSource = s.Files.OrderByDescending(f => f.Size).Take(max).Select(f => new { Size = Units.Bytes(f.Size), f.Path }).ToList();
        var note = Ui.Muted(s.Files.Count > max ? $"Largest {N(max)} of {N(s.Files.Count)} files." : $"{N(s.Files.Count)} files, {Units.Bytes(s.Bytes)}.");
        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(note, Dock.Top);
        note.Margin = new Thickness(0, 0, 0, 8);
        root.Children.Add(note);
        root.Children.Add(list);
        var w = new Window
        {
            Title = row.Category.Title, Width = 780, Height = 520, Owner = this, Content = root,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Icon = Icon,
        };
        Ui.ApplyWindowBackground(w);
        w.Show();
    }
}
