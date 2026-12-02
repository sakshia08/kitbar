// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Threading;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Kitbar.Core.Cleanup;
using Kitbar.Core.Monitor;

namespace Kitbar.App.Features.Apps;

public sealed class CleanerSettings
{
    /// <summary>Checked in the Cleaner window (remembered between visits).</summary>
    public List<string> Selected { get; set; } = CleanCategories.All.Where(c => c.DefaultSelected).Select(c => c.Id).ToList();
    /// <summary>What the user chose the last time they pressed "Clean selected" — the only things a scheduled run may clean.</summary>
    public List<string> LastCleaned { get; set; } = [];
    public CleanSchedule Schedule { get; set; } = CleanSchedule.Off;
    /// <summary>Temp files younger than this are left alone.</summary>
    public double SafetyAgeHours { get; set; } = 24;
    public DateTime? LastScheduledRunUtc { get; set; }
}

/// <summary>Clears caches and junk files, manually (with a preview) or on a schedule.</summary>
public sealed class CleanerModule(FeatureContext ctx) : FeatureModule<CleanerSettings>(ctx, "cleaner"), ICommandProvider
{
    private DispatcherTimer? _timer;
    private CancellationTokenSource? _scheduledRun;
    private CleanerWindow? _window;

    protected override void OnStart()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background, Ctx.Dispatcher) { Interval = TimeSpan.FromMinutes(10) };
        _timer.Tick += (_, _) => { _timer.Interval = TimeSpan.FromHours(1); CheckSchedule(); };
        _timer.Start();
        Track(() => { _timer?.Stop(); _timer = null; });
    }

    protected override void OnStop()
    {
        _scheduledRun?.Cancel();
        _window?.Close();
    }

    public IEnumerable<CommandItem> Commands()
    {
        yield return new CommandItem("Clean up junk files…", "Temp files, caches, crash dumps and more", _ => Open(), Id: "cleaner.open");
    }

    public void Open()
    {
        if (_window is null)
        {
            _window = new CleanerWindow(Settings, SaveSettings, Ctx.DataDir);
            _window.Closed += (_, _) => { _window = null; NotifyUpdated(); };
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private TimeSpan SafetyAge => CleanRules.SafetyAge(Settings.SafetyAgeHours);

    private void CheckSchedule()
    {
        if (!IsRunning || _scheduledRun is not null || _window is not null) return; // never compete with the window
        var s = Settings;
        if (!CleanRules.IsDue(s.Schedule, s.LastScheduledRunUtc, DateTime.UtcNow)) return;
        var ids = CleanRules.ScheduledCategories(s.LastCleaned);
        s.LastScheduledRunUtc = DateTime.UtcNow;
        SaveSettings();
        if (ids.Count == 0) { Log.Info("Cleaner schedule: nothing chosen yet, skipped"); return; }

        var cts = _scheduledRun = new CancellationTokenSource();
        var age = SafetyAge;
        var dataDir = Ctx.DataDir;
        Task.Run(() =>
        {
            var scans = new List<CleanerScan>();
            foreach (var id in ids)
            {
                cts.Token.ThrowIfCancellationRequested();
                if (CleanCategories.Find(id) is not { Schedulable: true } cat) continue; // belt and braces: never the Recycle Bin
                var scan = CleanerEngine.Scan(cat, age, dataDir, cts.Token);
                if (!scan.Unavailable) scans.Add(scan);
            }
            return CleanerEngine.Clean(scans, null, null, cts.Token);
        }, cts.Token).ContinueWith(t =>
        {
            _scheduledRun = null;
            cts.Dispose();
            if (t.IsCanceled) return;
            if (t.Exception is { } ex) { Log.Error("Scheduled clean-up failed", ex.GetBaseException()); return; }
            var r = t.Result;
            NotifyUpdated();
            if (r.Freed > 0 || r.Deleted > 0)
                Ctx.Tray.Notify("Cleaner", $"Freed {Units.Bytes(r.Freed)} of junk files" + (r.Skipped > 0 ? $" ({r.Skipped} in use, skipped)" : "") + ".");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    public override FrameworkElement CreateTile() =>
        Ui.Stack(Ui.Button("Clean up junk files…", Open, accent: true));

    public override FrameworkElement CreateSettings()
    {
        var s = Settings;
        var schedule = Ui.Combo([CleanSchedule.Off, CleanSchedule.Weekly, CleanSchedule.Monthly], s.Schedule,
            x => x switch { CleanSchedule.Weekly => "Weekly", CleanSchedule.Monthly => "Monthly", _ => "Off" },
            x =>
            {
                Settings.Schedule = x;
                if (x != CleanSchedule.Off && Settings.LastScheduledRunUtc is null) Settings.LastScheduledRunUtc = DateTime.UtcNow;
                SaveSettings();
                NotifyUpdated();
            });
        double[] ages = [6, 24, 72, 168];
        var age = Ui.Combo(ages, ages.Contains(s.SafetyAgeHours) ? s.SafetyAgeHours : 24,
            h => h < 24 ? $"{h:0} hours" : h < 168 ? $"{h / 24:0} day{(h > 24 ? "s" : "")}" : "1 week",
            h => { Settings.SafetyAgeHours = h; SaveSettings(); });

        var scheduled = Ui.Muted("");
        Bind(scheduled, () =>
        {
            var ids = CleanRules.ScheduledCategories(Settings.LastCleaned);
            var names = ids.Select(i => CleanCategories.Find(i)!.Title);
            var next = CleanRules.NextRun(Settings.Schedule, Settings.LastScheduledRunUtc, DateTime.UtcNow);
            scheduled.Text = Settings.Schedule == CleanSchedule.Off ? "Scheduled cleaning is off."
                : ids.Count == 0 ? "Clean once from the Cleaner window first — the schedule repeats what you chose there."
                : $"Runs {string.Join(", ", names).ToLowerInvariant()}" + (next is { } n ? $" · next {n.ToLocalTime():d MMM}" : "") +
                  ". The Recycle Bin is never emptied on a schedule.";
        });

        return Ui.Stack(
            Ui.Card(Ui.Stack(
                Ui.Row("Clean automatically", schedule, "Repeats the categories you last cleaned, silently, and tells you how much was freed"),
                scheduled)),
            Ui.Card(Ui.Row("Keep temp files newer than", age, "Files other apps may still need are left alone")),
            Ui.Card(Ui.Stack(Ui.Button("Open Cleaner…", Open, accent: true))));
    }
}
