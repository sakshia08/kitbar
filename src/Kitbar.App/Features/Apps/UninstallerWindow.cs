// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using Kitbar.App.Features.MediaTools;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Kitbar.Core.Cleanup;

namespace Kitbar.App.Features.Apps;

/// <summary>Installed apps → confirm → run the app's own uninstaller → wait → leftover checklist.</summary>
internal sealed class UninstallerWindow : Window
{
    private readonly UninstallerSettings _settings;
    private readonly Action _save;
    private readonly string _dataDir;
    private readonly TextBox _search = new() { MinWidth = 260 };
    private readonly ListView _list = new() { SelectionMode = SelectionMode.Single };
    private readonly TextBlock _count = Ui.Muted("");
    private readonly JobPanel _job = new();
    private readonly Button _uninstall;
    private readonly Button _refresh;
    private readonly Button _scanNow;
    private List<InstalledApp> _apps = [];
    private CancellationTokenSource? _background;
    private TaskCompletionSource? _scanNowSignal;
    private string _sortBy = nameof(InstalledApp.Name);
    private bool _sortDescending;

    public UninstallerWindow(UninstallerSettings settings, Action save, string dataDir)
    {
        _settings = settings;
        _save = save;
        _dataDir = dataDir;
        Title = "Uninstaller";
        Width = 980;
        Height = 640;
        MinWidth = 640;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/kitbar.ico"));
        Ui.ApplyWindowBackground(this);

        var grid = new GridView();
        grid.Columns.Add(new GridViewColumn { Header = "", CellTemplate = IconTemplate(), Width = 40 });
        foreach (var (header, path, width) in new[]
                 {
                     ("Name", nameof(InstalledApp.Name), 280.0), ("Publisher", nameof(InstalledApp.Publisher), 190.0),
                     ("Version", nameof(InstalledApp.Version), 110.0), ("Size", nameof(InstalledApp.SizeText), 80.0),
                     ("Installed", nameof(InstalledApp.InstallDateText), 100.0), ("For", nameof(InstalledApp.SourceText), 80.0),
                 })
        {
            var h = new GridViewColumnHeader { Content = header, Tag = path };
            h.Click += (_, _) => SortBy(path);
            grid.Columns.Add(new GridViewColumn { Header = h, DisplayMemberBinding = new Binding(path), Width = width });
        }
        _list.View = grid;
        _list.SelectionChanged += (_, _) => UpdateButtons();
        _list.MouseDoubleClick += (_, _) => { if (_list.SelectedItem is InstalledApp) _ = UninstallAsync(); };

        _search.ToolTip = "Search by name or publisher";
        _search.TextChanged += (_, _) => Filter();
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var label = Ui.Label("Search  ");
        DockPanel.SetDock(label, Dock.Left);
        DockPanel.SetDock(_count, Dock.Right);
        _count.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(label);
        top.Children.Add(_count);
        _search.HorizontalAlignment = HorizontalAlignment.Left;
        top.Children.Add(_search);

        _uninstall = Ui.Button("Uninstall…", () => _ = UninstallAsync(), accent: true);
        _refresh = Ui.Button("Refresh", () => _ = LoadAsync());
        _scanNow = Ui.Button("Uninstaller is done — find leftovers", () => _scanNowSignal?.TrySetResult());
        _scanNow.Visibility = Visibility.Collapsed;
        var footer = Ui.Stack(_job, Ui.Spacer(4), Ui.Wrap(_uninstall, _scanNow, Ui.Button("Open install folder", OpenFolder), _refresh));
        footer.Margin = new Thickness(0, 8, 0, 0);
        _job.BusyChanged += _ => UpdateButtons();

        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(footer);
        root.Children.Add(_list);
        Content = root;

        Loaded += (_, _) => _ = LoadAsync();
        Closing += (_, e) =>
        {
            if (_job.IsBusy && _scanNowSignal is not null) { e.Cancel = true; Osd.Show("Waiting for the uninstaller — press Cancel first"); }
        };
        Closed += (_, _) => _background?.Cancel();
        UpdateButtons();
    }

    private static DataTemplate IconTemplate()
    {
        var f = new FrameworkElementFactory(typeof(System.Windows.Controls.Image));
        f.SetBinding(System.Windows.Controls.Image.SourceProperty, new Binding(nameof(InstalledApp.Icon)));
        f.SetValue(WidthProperty, 20.0);
        f.SetValue(HeightProperty, 20.0);
        return new DataTemplate { VisualTree = f };
    }

    private void UpdateButtons()
    {
        var app = _list.SelectedItem as InstalledApp;
        _uninstall.IsEnabled = app is { NoRemove: false } && !_job.IsBusy;
        _refresh.IsEnabled = !_job.IsBusy;
        _uninstall.ToolTip = app is { NoRemove: true } ? "This app says it can't be removed" : null;
    }

    private async Task LoadAsync()
    {
        if (_job.IsBusy) return;
        _background?.Cancel();
        _count.Text = "";
        List<InstalledApp>? apps = null;
        await _job.RunAsync("Reading installed apps…", job =>
        {
            apps = AppCatalog.Read(job.Token);
            return Task.FromResult<string?>($"{apps.Count} apps installed.");
        });
        if (apps is null) return;
        _apps = apps;
        Filter();
        StartBackgroundDetails(apps);
    }

    /// <summary>Icons and missing sizes, one app at a time, off the UI thread.</summary>
    private void StartBackgroundDetails(List<InstalledApp> apps)
    {
        var cts = _background = new CancellationTokenSource();
        Task.Run(() =>
        {
            foreach (var a in apps)
            {
                if (cts.IsCancellationRequested) return;
                var icon = AppCatalog.LoadIcon(a);
                if (icon is not null) Dispatcher.BeginInvoke(() => a.Icon = icon);
            }
            foreach (var a in apps.Where(a => a.Size is null))
            {
                if (cts.IsCancellationRequested) return;
                long? size = null;
                try { size = AppCatalog.MeasureSize(a, cts.Token); } catch (OperationCanceledException) { return; }
                if (size is not null) Dispatcher.BeginInvoke(() => a.Size = size);
            }
        }, cts.Token);
    }

    private void SortBy(string path)
    {
        _sortDescending = _sortBy == path && !_sortDescending;
        _sortBy = path;
        Filter();
    }

    private void Filter()
    {
        var q = _search.Text.Trim();
        IEnumerable<InstalledApp> rows = q.Length == 0 ? _apps : _apps.Where(a =>
            a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) || a.Publisher.Contains(q, StringComparison.CurrentCultureIgnoreCase));
        Func<InstalledApp, object?> key = _sortBy switch
        {
            nameof(InstalledApp.SizeText) => a => a.Size ?? -1,
            nameof(InstalledApp.InstallDateText) => a => a.InstallDate ?? DateTime.MinValue,
            nameof(InstalledApp.Publisher) => a => a.Publisher,
            nameof(InstalledApp.Version) => a => a.Version,
            nameof(InstalledApp.SourceText) => a => a.SourceText,
            _ => a => a.Name,
        };
        var cmp = Comparer<object?>.Create((x, y) => x is string sx && y is string sy
            ? StringComparer.CurrentCultureIgnoreCase.Compare(sx, sy) : Comparer<object?>.Default.Compare(x, y));
        rows = _sortDescending ? rows.OrderByDescending(key, cmp) : rows.OrderBy(key, cmp);
        _list.ItemsSource = rows.ToList();
        _count.Text = q.Length == 0 ? $"{_apps.Count} apps" : $"{((List<InstalledApp>)_list.ItemsSource).Count} of {_apps.Count}";
    }

    private void OpenFolder()
    {
        if (_list.SelectedItem is not InstalledApp { InstallLocation: { } loc } || !Directory.Exists(loc)) { Osd.Show("No install folder known"); return; }
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{loc}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Opening install folder failed", ex); }
    }

    // ---- uninstall flow

    private async Task UninstallAsync()
    {
        if (_list.SelectedItem is not InstalledApp app || _job.IsBusy) return;
        if (app.NoRemove) return;
        if (app.Name.StartsWith(AppInfo.Name, StringComparison.OrdinalIgnoreCase) && app.Name.Length <= AppInfo.Name.Length + 12)
        {
            MessageBox.Show(this, $"{AppInfo.Name} can't uninstall itself. Use Windows Settings → Apps instead.", "Uninstaller");
            return;
        }
        if (!app.IsStoreApp && app.Hive == Microsoft.Win32.RegistryHive.CurrentUser && CleanupFs.IsElevated)
        {
            // A per-user entry can be edited by any program you run; never run its command with admin rights.
            MessageBox.Show(this, $"{app.Name} is installed just for you, and Kitbar is running as administrator. " +
                "Run Kitbar normally (not as administrator) to uninstall this app.", "Uninstaller", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!Confirm(app, out var quiet)) return;
        _settings.PreferQuiet = quiet;
        _save();

        bool proceed = false;
        _scanNowSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await _job.RunAsync($"Uninstalling {app.Name}…", async job =>
            {
                if (app.IsStoreApp) await RemovePackage(app, job);
                else await RunUninstaller(app, quiet, job);
                proceed = true;
                return null;
            });
        }
        finally
        {
            _scanNowSignal = null;
            _scanNow.Visibility = Visibility.Collapsed;
        }
        if (!proceed) { _ = LoadAsync(); return; }
        await FindLeftoversAsync(app);
    }

    private bool Confirm(InstalledApp app, out bool quiet)
    {
        var quietBox = new CheckBox
        {
            Content = Ui.Label("Quiet — run the uninstaller without its windows"), IsChecked = app.CanQuiet && _settings.PreferQuiet,
            Visibility = app.CanQuiet ? Visibility.Visible : Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0),
        };
        var text = app.IsStoreApp
            ? $"Windows will remove {app.Name}."
            : $"Kitbar will run {app.Name}'s own uninstaller.";
        var d = new Window
        {
            Title = "Uninstall", Owner = this, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Icon = Icon, ShowInTaskbar = false,
        };
        Ui.ApplyWindowBackground(d);
        var ok = Ui.Button("Uninstall", () => d.DialogResult = true, accent: true);
        ok.IsDefault = true;
        var cancel = Ui.Button("Cancel", () => d.DialogResult = false);
        cancel.IsCancel = true;
        var body = Ui.Stack(
            Ui.Heading($"Uninstall {app.Name}?", 18),
            Ui.Label(text),
            Ui.Muted("Afterwards Kitbar looks for leftover files, shortcuts and settings and shows them to you. Nothing else is removed without your OK."),
            quietBox, Ui.Spacer(14), Ui.Wrap(ok, cancel));
        body.Margin = new Thickness(20);
        body.MaxWidth = 460;
        d.Content = body;
        var result = d.ShowDialog() == true;
        quiet = app.CanQuiet && quietBox.IsChecked == true;
        return result;
    }

    private async Task RunUninstaller(InstalledApp app, bool quiet, JobContext job)
    {
        string file, args;
        if (app.MsiProductCode is { } code) { file = "msiexec.exe"; args = UninstallCommand.MsiArguments(code, quiet); }
        else (file, args) = UninstallCommand.Split(quiet && !string.IsNullOrWhiteSpace(app.QuietUninstallString) ? app.QuietUninstallString : app.UninstallString);
        if (string.IsNullOrWhiteSpace(file)) throw new InvalidOperationException("This app doesn't say how to uninstall it.");
        file = Environment.ExpandEnvironmentVariables(file);
        if (Path.IsPathRooted(file) && !File.Exists(file))
            throw new InvalidOperationException($"Its uninstaller is missing ({file}). The app may already be gone; use Refresh.");

        Log.Info($"Uninstalling {app.Name}: {file} {args}");
        var psi = new ProcessStartInfo(file, args) { UseShellExecute = true };
        var dir = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) psi.WorkingDirectory = dir;
        Process? p;
        try { p = Process.Start(psi); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { throw new OperationCanceledException("Administrator permission was declined."); }

        job.Status($"Waiting for {app.Name}'s uninstaller to finish…");
        if (p is not null)
            using (p) await p.WaitForExitAsync(job.Token);

        // Many uninstallers hand off to a copy of themselves and exit at once: wait until the entry disappears.
        var started = DateTime.UtcNow;
        bool shownButton = false;
        while (AppCatalog.StillInstalled(app))
        {
            job.Token.ThrowIfCancellationRequested();
            if (!shownButton && DateTime.UtcNow - started > TimeSpan.FromSeconds(4))
            {
                shownButton = true;
                job.Status($"{app.Name} is still listed as installed. Finish its uninstaller if it's open, or press the button when it's done.");
                await Dispatcher.InvokeAsync(() => _scanNow.Visibility = Visibility.Visible);
            }
            if (DateTime.UtcNow - started > TimeSpan.FromMinutes(30)) break;
            var signal = _scanNowSignal?.Task ?? Task.CompletedTask;
            if (await Task.WhenAny(signal, Task.Delay(2000, job.Token)) == signal) break;
        }
    }

    private static async Task RemovePackage(InstalledApp app, JobContext job)
    {
        job.Status($"Windows is removing {app.Name}…");
        var pm = new global::Windows.Management.Deployment.PackageManager();
        var op = pm.RemovePackageAsync(app.PackageFullName!);
        var result = await op.AsTask(job.Token);
        if (result.ExtendedErrorCode is { } err && err.HResult != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.ErrorText) ? err.Message : result.ErrorText);
    }

    private async Task FindLeftoversAsync(InstalledApp app)
    {
        List<Leftover>? leftovers = null;
        bool stillInstalled = true;
        await _job.RunAsync($"Looking for leftovers of {app.Name}…", job =>
        {
            stillInstalled = AppCatalog.StillInstalled(app);
            var all = AppCatalog.ReadAllRaw(); // every entry and package, hidden ones too: their folders and names are protected
            leftovers = LeftoverScanner.Scan(app, stillInstalled, all, _dataDir, job.Token);
            return Task.FromResult<string?>(leftovers.Count == 0
                ? (stillInstalled ? $"{app.Name} still appears to be installed. No leftovers found." : $"{app.Name} was removed cleanly — no leftovers found.")
                : $"Found {leftovers.Count} leftover{(leftovers.Count == 1 ? "" : "s")} of {app.Name}.");
        });
        _ = LoadAsync();
        if (leftovers is { Count: > 0 })
        {
            var w = new UninstallerLeftoversWindow(app, leftovers, stillInstalled, Path.Combine(_dataDir, "backups")) { Owner = this };
            w.Show();
        }
    }
}
