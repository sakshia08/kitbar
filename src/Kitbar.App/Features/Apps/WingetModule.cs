// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Kitbar.Core.Packages;

namespace Kitbar.App.Features.Apps;

public sealed class WingetSettings
{
    /// <summary>Hours between background checks; 0 = never.</summary>
    public int CheckHours { get; set; } = 12;
    /// <summary>Adds --include-unknown (apps whose installed version winget can't tell).</summary>
    public bool IncludeUnknown { get; set; }
    /// <summary>Package Ids Kitbar never offers to update (kept here rather than as winget pins).</summary>
    public List<string> Excluded { get; set; } = [];
    public DateTime? LastCheckUtc { get; set; }
    /// <summary>"Id@version" of updates already announced, so each new set is announced once.</summary>
    public List<string> Notified { get; set; } = [];
}

/// <summary>
/// App manager on top of winget: finds updates in the background, and installs / updates / uninstalls apps
/// one at a time from a queue (the window can close while work continues).
/// </summary>
public sealed class WingetModule(FeatureContext ctx) : FeatureModule<WingetSettings>(ctx, "winget"), ICommandProvider
{
    public static readonly int[] CheckChoices = [0, 6, 12, 24];

    private DispatcherTimer? _timer;
    private Task<bool>? _check;
    private List<WingetPackage> _updates = [];
    private DateTime? _lastCheck;
    private string? _checkError;
    private WingetQueue? _queue;

    public WingetQueue Queue => _queue ??= CreateQueue();

    /// <summary>Everything the last check found, including skipped and explicit-only packages.</summary>
    public IReadOnlyList<WingetPackage> AllUpdates => _updates;

    /// <summary>Updates "Update all" would apply: not skipped, not pinned in winget.</summary>
    public IReadOnlyList<WingetPackage> ActionableUpdates => _updates.Where(p => !p.ExplicitOnly && !IsExcluded(p.Id)).ToList();

    public bool IsChecking => _check is { IsCompleted: false };
    public DateTime? LastCheck => _lastCheck ?? Settings.LastCheckUtc?.ToLocalTime();
    public string? CheckError => _checkError;
    public bool IncludeUnknown => Settings.IncludeUnknown;
    public IReadOnlyList<string> Excluded => Settings.Excluded;

    /// <summary>Raised on the UI thread whenever updates, the queue or settings change (the window listens).</summary>
    public event Action? StateChanged;

    private WingetQueue CreateQueue()
    {
        var q = new WingetQueue(Ctx.Dispatcher);
        q.Changed += Changed;
        q.Finished += OnJobFinished;
        return q;
    }

    private void Changed()
    {
        NotifyUpdated();
        StateChanged?.Invoke();
    }

    protected override void OnStart()
    {
        // First look shortly after sign-in, then every 15 minutes see whether a check is due (survives sleep).
        _timer = new DispatcherTimer(TimeSpan.FromMinutes(3), DispatcherPriority.Background, (_, _) =>
        {
            _timer!.Interval = TimeSpan.FromMinutes(15);
            if (IsDue()) _ = CheckAsync(announce: true);
        }, Ctx.Dispatcher);
        _timer.Start();
        Track(() => { _timer?.Stop(); _timer = null; });
        // Locate winget off the UI thread; tiles and pages only read the cached answer.
        WingetClient.AvailabilityChanged += OnAvailabilityChanged;
        Track(() => WingetClient.AvailabilityChanged -= OnAvailabilityChanged);
        _ = WingetClient.RefreshAsync();
    }

    private void OnAvailabilityChanged() => Ctx.Dispatcher.BeginInvoke(Changed);

    protected override void OnStop()
    {
        _queue?.CancelQueued(); // let a running installer finish; stopping it midway can leave a half-installed app
        WingetWindow.CloseIfOpen();
    }

    private bool IsDue()
    {
        if (Settings.CheckHours <= 0) return false;
        return Settings.LastCheckUtc is not { } last || DateTime.UtcNow - last >= TimeSpan.FromHours(Settings.CheckHours);
    }

    public bool IsExcluded(string id) => Settings.Excluded.Contains(id, StringComparer.OrdinalIgnoreCase);

    public void SetExcluded(string id, bool excluded)
    {
        id = id.Trim();
        if (id.Length == 0) return;
        Settings.Excluded.RemoveAll(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (excluded) Settings.Excluded.Add(id);
        SaveSettings();
        Changed();
    }

    /// <summary>
    /// Asks winget which apps have updates. With <paramref name="announce"/>, shows a tray notification when the
    /// set contains something not announced before. Returns false when the check failed.
    /// </summary>
    public Task<bool> CheckAsync(bool announce)
    {
        if (!Ctx.Dispatcher.CheckAccess()) return Ctx.Dispatcher.Invoke(() => CheckAsync(announce));
        if (_check is { IsCompleted: false } running) return running;
        _check = RunCheckAsync(announce);
        Changed();
        return _check;
    }

    private async Task<bool> RunCheckAsync(bool announce)
    {
        try
        {
            if (await Task.Run(WingetClient.Find) is null) { _checkError = "winget isn't installed"; return false; }
            var includeUnknown = Settings.IncludeUnknown;
            var found = await Task.Run(() => WingetClient.ListUpgradesAsync(includeUnknown));
            _updates = found.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            _checkError = null;
            _lastCheck = DateTime.Now;
            Settings.LastCheckUtc = DateTime.UtcNow;

            var keys = ActionableUpdates.Select(p => p.UpdateKey).ToList();
            bool fresh = keys.Any(k => !Settings.Notified.Contains(k));
            Settings.Notified = keys;
            SaveSettings();
            if (announce && fresh && IsRunning)
            {
                int n = keys.Count;
                Ctx.Tray.Notify("App updates", n == 1 ? "1 app can be updated" : $"{n} apps can be updated");
            }
            Log.Info($"winget: {_updates.Count} updates ({keys.Count} actionable)");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Checking for app updates failed", ex);
            _checkError = ex.Message;
            return false;
        }
        finally { Changed(); }
    }

    private void OnJobFinished(WingetJob job)
    {
        if (job.State != WingetJobState.Done) return;
        if (job.Kind is WingetJobKind.Upgrade or WingetJobKind.Uninstall)
            _updates.RemoveAll(p => p.Id.Equals(job.Package.Id, StringComparison.OrdinalIgnoreCase));
        if (!Queue.IsBusy)
        {
            var failed = Queue.Jobs.Count(j => j.State == WingetJobState.Failed);
            Log.Info($"winget queue finished ({failed} failed so far)");
        }
    }

    // ---------------------------------------------------------------- actions

    public void Enqueue(WingetJobKind kind, IEnumerable<WingetPackage> packages)
    {
        if (!Ctx.Dispatcher.CheckAccess()) { Ctx.Dispatcher.BeginInvoke(() => Enqueue(kind, packages)); return; }
        foreach (var p in packages) Queue.Enqueue(kind, p);
    }

    public void UpdateAll() => Enqueue(WingetJobKind.Upgrade, ActionableUpdates);

    public void OpenWindow(WingetWindow.Tab tab = WingetWindow.Tab.Updates) => Ctx.Dispatcher.BeginInvoke(() => WingetWindow.Open(this, tab));

    private async void CheckFromCommand()
    {
        if (!WingetClient.IsAvailable) { OpenWindow(); return; }
        Osd.Show("Checking for app updates…");
        if (!await CheckAsync(announce: false)) { Osd.Show("Couldn't check for updates: " + _checkError, 3); return; }
        int n = ActionableUpdates.Count;
        Osd.Show(n == 0 ? "All apps are up to date" : n == 1 ? "1 app can be updated" : $"{n} apps can be updated", 2.5);
    }

    public IEnumerable<CommandItem> Commands()
    {
        yield return new CommandItem("Check for app updates", "Ask winget which installed apps have newer versions", _ => CheckFromCommand(), Id: "winget.check");
        yield return new CommandItem("Open app manager", "Update, install and uninstall apps with winget", _ => OpenWindow(), Id: "winget.open");
        int n = ActionableUpdates.Count;
        if (n > 0)
            yield return new CommandItem($"Update all apps ({n})", string.Join(", ", ActionableUpdates.Take(4).Select(p => p.Name)) + (n > 4 ? "…" : ""),
                _ => { UpdateAll(); OpenWindow(); }, Id: "winget.updateAll");
    }

    // ---------------------------------------------------------------- UI

    /// <summary>One line describing what's going on, for the tile and the window.</summary>
    public string Summary()
    {
        if (_queue?.Current is { } job)
        {
            int more = _queue.QueuedCount;
            return $"{job.Verb} {job.Package.Name}…" + (more > 0 ? $" ({more} more queued)" : "");
        }
        if (IsChecking) return "Checking for updates…";
        if (_checkError is not null) return "Couldn't check: " + _checkError;
        if (LastCheck is null) return "Not checked yet";
        int n = ActionableUpdates.Count;
        return n switch { 0 => "All apps are up to date", 1 => "1 update available", _ => $"{n} updates available" };
    }

    public override FrameworkElement CreateTile()
    {
        var root = new StackPanel();
        return Bind(root, () =>
        {
            root.Children.Clear();
            if (!WingetClient.IsAvailable)
            {
                root.Children.Add(Ui.Label("winget isn't installed"));
                root.Children.Add(Ui.Muted("It comes with \"App Installer\" from the Microsoft Store."));
                root.Children.Add(Ui.Spacer(6));
                root.Children.Add(Ui.Wrap(Ui.Button("Get App Installer", WingetClient.OpenStorePage, accent: true)));
                return;
            }
            root.Children.Add(Ui.Label(Summary(), bold: true));
            if (LastCheck is { } t && _queue?.Current is null && !IsChecking)
                root.Children.Add(Ui.Muted($"Checked {(t.Date == DateTime.Today ? t.ToString("t") : t.ToString("g"))}"));
            root.Children.Add(Ui.Spacer(6));
            var buttons = new List<UIElement>();
            if (ActionableUpdates.Count > 0) buttons.Add(Ui.Button("Review", () => OpenWindow(WingetWindow.Tab.Updates), accent: true));
            else buttons.Add(Ui.Button("Open", () => OpenWindow(WingetWindow.Tab.Updates)));
            if (ActionableUpdates.Count > 0 && _queue?.IsBusy != true) buttons.Add(Ui.Button("Update all", UpdateAll));
            if (!IsChecking && _queue?.IsBusy != true) buttons.Add(Ui.Button("Check now", () => _ = CheckAsync(announce: false)));
            root.Children.Add(Ui.Wrap([.. buttons]));
        });
    }

    public override FrameworkElement CreateSettings()
    {
        var checkStatus = Ui.Muted("");
        var checkNow = Ui.Button("Check now", () => _ = CheckAsync(announce: false));
        Bind(checkStatus, () =>
        {
            checkStatus.Text = !WingetClient.IsAvailable ? "winget isn't installed." : Summary() +
                (LastCheck is { } t && !IsChecking ? $" · last checked {t:g}" : "");
            checkNow.IsEnabled = !IsChecking && WingetClient.IsAvailable;
        });

        var interval = Ui.Combo(CheckChoices, CheckChoices.Contains(Settings.CheckHours) ? Settings.CheckHours : 12,
            h => h == 0 ? "Off" : $"Every {h} hours", h => { Settings.CheckHours = h; SaveSettings(); });
        var unknown = Ui.Toggle("Include apps with unknown versions", Settings.IncludeUnknown, v =>
        {
            Settings.IncludeUnknown = v;
            SaveSettings();
            _ = CheckAsync(announce: false);
        });

        var checking = Ui.Card(Ui.Stack(
            Ui.Row("Check for app updates", interval, "Runs winget quietly in the background and notifies you once per new set of updates"),
            unknown,
            Ui.Muted("Adds --include-unknown. Some of these apps always look updatable because winget can't read their version."),
            Ui.Spacer(8),
            Ui.Wrap(checkNow, Ui.Button("Open app manager", () => OpenWindow())),
            checkStatus), "Updates");

        // Skipped apps
        var list = new StackPanel();
        var add = new TextBox { MinWidth = 220, ToolTip = "Package Id, e.g. Discord.Discord" };
        void Add() { SetExcluded(add.Text, true); add.Text = ""; }
        add.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Add(); };
        Bind(list, () =>
        {
            list.Children.Clear();
            if (Settings.Excluded.Count == 0) list.Children.Add(Ui.Muted("No skipped apps."));
            foreach (var id in Settings.Excluded.ToList())
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var remove = Ui.Button("Remove", () => SetExcluded(id, false));
                remove.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                row.Children.Add(Ui.Label(id));
                list.Children.Add(row);
            }
        });
        var skipped = Ui.Card(Ui.Stack(
            Ui.Muted("Kitbar won't offer updates for these apps, and \"Update all\" leaves them alone. (Kept by Kitbar, not as winget pins.)"),
            Ui.Spacer(6), list, Ui.Spacer(6),
            Ui.Horizontal(add, new Border { Width = 8 }, Ui.Button("Skip", Add))), "Skipped apps");

        var about = Ui.Card(Ui.Stack(
            Ui.Muted(WingetClient.CachedPath is { } path ? "winget: " + path : "winget isn't installed. It comes with \"App Installer\" from the Microsoft Store."),
            WingetClient.IsAvailable ? null : Ui.Wrap(Ui.Button("Get App Installer", WingetClient.OpenStorePage, accent: true)),
            Ui.Muted("Some installers ask for administrator permission (a UAC prompt) while they run; approve it to continue.")), "winget");

        return Ui.Stack(checking, skipped, about);
    }
}
