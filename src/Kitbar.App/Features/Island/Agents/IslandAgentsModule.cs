// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Kitbar.Core.Agents;

namespace Kitbar.App.Features.Island.Agents;

public sealed class IslandAgentsSettings
{
    public bool ClaudeEnabled { get; set; } = true;
    public bool CodexEnabled { get; set; } = true;
    public bool FinishNotifications { get; set; } = true;
    public bool ShowCost { get; set; } = true;
    /// <summary>Optional override for the Claude Code config or projects folder.</summary>
    public string ClaudeFolder { get; set; } = "";
    /// <summary>Optional override for the Codex home or sessions folder.</summary>
    public string CodexFolder { get; set; } = "";
}

/// <summary>What one background refresh found.</summary>
internal sealed record AgentScanResult(
    IReadOnlyList<AgentSnapshot> Snapshots, IReadOnlyList<FinishedRun> Finished, DateTimeOffset At, IReadOnlyList<AgentSource> Sources);

internal sealed record AgentSource(AgentKind Agent, IReadOnlyList<string> Roots, bool Found, int Files);

/// <summary>
/// "AI agents" island section: reads the local transcripts Claude Code and Codex write, and shows today's tokens,
/// API-equivalent value, the 5-hour window, the last 7 days and which sessions are working right now.
/// Local files only: no network, no credentials.
/// </summary>
public sealed class IslandAgentsModule(FeatureContext ctx) : FeatureModule<IslandAgentsSettings>(ctx, "islandAgents"), IIslandExtension
{
    public const string Title = "AI agents";
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DoneFor = TimeSpan.FromSeconds(10);

    private sealed record Config(bool Claude, bool Codex, string ClaudeFolder, string CodexFolder);

    // shared between threads
    private volatile Config _config = new(true, true, "", "");
    private CancellationTokenSource? _cts;
    private SemaphoreSlim? _wake;

    // background task only (guarded: a quick stop/start can briefly overlap two loops)
    private readonly object _scanGate = new();
    private List<AgentLogScanner> _scanners = new();
    private Config? _scannersFor;

    // UI thread only
    private AgentScanResult? _result;
    private FinishedRun? _done;
    private DateTime _doneUntil;

    public string? SectionTitle => Title;
    public int SectionOrder => 60;

    protected override void OnStart()
    {
        UpdateConfig();
        _cts = new CancellationTokenSource();
        _wake = new SemaphoreSlim(0);
        var token = _cts.Token;
        var wake = _wake;
        _ = Task.Run(async () =>
        {
            try
            {
                do
                {
                    try
                    {
                        var result = Scan();
                        _ = Ctx.Dispatcher.BeginInvoke(() => Apply(result));
                    }
                    catch (Exception ex) { Log.Error("AI agents refresh failed", ex); }
                    await wake.WaitAsync(Interval, token).ConfigureAwait(false);
                }
                while (!token.IsCancellationRequested);
            }
            catch (OperationCanceledException) { }
        }, token).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    protected override void OnStop()
    {
        _cts?.Cancel();
        _cts = null;
        _wake = null;
        _done = null;
    }

    private void UpdateConfig()
    {
        var s = Settings;
        _config = new Config(s.ClaudeEnabled, s.CodexEnabled, s.ClaudeFolder?.Trim() ?? "", s.CodexFolder?.Trim() ?? "");
    }

    /// <summary>Applies changed settings and refreshes right away.</summary>
    private void Changed()
    {
        SaveSettings();
        UpdateConfig();
        RefreshNow();
        NotifyUpdated();
    }

    public void RefreshNow()
    {
        try { _wake?.Release(); } catch (SemaphoreFullException) { }
    }

    private AgentScanResult Scan()
    {
        lock (_scanGate) return ScanLocked();
    }

    private AgentScanResult ScanLocked()
    {
        var cfg = _config;
        if (cfg != _scannersFor)
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Func<string, string?> env = Environment.GetEnvironmentVariable;
            _scanners = new();
            if (cfg.Claude) _scanners.Add(new AgentLogScanner(AgentKind.ClaudeCode, AgentLogLocations.ClaudeRoots(home, env, cfg.ClaudeFolder)));
            if (cfg.Codex) _scanners.Add(new AgentLogScanner(AgentKind.Codex, AgentLogLocations.CodexRoots(home, env, cfg.CodexFolder)));
            _scannersFor = cfg;
        }
        var now = DateTimeOffset.UtcNow;
        var snapshots = new List<AgentSnapshot>();
        var finished = new List<FinishedRun>();
        var sources = new List<AgentSource>();
        foreach (var s in _scanners)
        {
            try
            {
                s.Scan(now);
                finished.AddRange(s.Tracker.CollectFinished(now));
                snapshots.Add(s.Snapshot(now, TimeZoneInfo.Local));
            }
            catch (Exception ex) { Log.Error($"{AgentNames.Name(s.Agent)} logs could not be read", ex); }
            sources.Add(new AgentSource(s.Agent, s.Roots, s.Found, s.FileCount));
        }
        return new AgentScanResult(snapshots, finished, now, sources);
    }

    private void Apply(AgentScanResult result)
    {
        if (!IsRunning) return;
        _result = result;
        foreach (var run in result.Finished)
        {
            var project = run.Project.Length > 0 ? run.Project : "session";
            if (Settings.FinishNotifications)
                Ctx.Tray.Notify($"{AgentNames.Name(run.Agent)} finished", $"{project} · {AgentFormat.Duration(run.Duration)}");
            _done = run;
            _doneUntil = DateTime.UtcNow + DoneFor;
        }
        NotifyUpdated();
    }

    // ---- island ----

    public IEnumerable<IslandActivity> Activities()
    {
        if (!IsRunning) yield break;
        if (_done is { } done && DateTime.UtcNow < _doneUntil)
            yield return new IslandActivity("agents.done", 45, "✓", Fit($"{AgentNames.Short(done.Agent)} done", done.Project),
                IslandStyle.Good, Alert: true, OpenSection: Title);

        var working = _result?.Snapshots.SelectMany(s => s.Sessions.Where(w => w.IsWorking)).OrderByDescending(w => w.LastWrite).ToList();
        if (working is { Count: > 0 })
        {
            var top = working[0];
            var text = Fit(AgentNames.Short(top.Agent), top.Project, working.Count - 1);
            yield return new IslandActivity("agents.work", 45, "✳", text, IslandStyle.Accent, OpenSection: Title);
        }
    }

    /// <summary>"Claude · kitbar +1", kept under ~28 characters.</summary>
    private static string Fit(string head, string project, int more = 0)
    {
        var tail = more > 0 ? $" +{more}" : "";
        if (project.Length == 0) return head + (more > 0 ? tail : " at work");
        int room = 28 - head.Length - 3 - tail.Length;
        if (project.Length > room) project = project[..Math.Max(1, room - 1)] + "…";
        return $"{head} · {project}{tail}";
    }

    public FrameworkElement? CreateSection()
    {
        var host = new Grid { Width = 480, Height = 220 };
        return Bind(host, () =>
        {
            host.Children.Clear();
            host.Children.Add(AgentCards.Build(_result, Settings.ShowCost, Settings.ClaudeEnabled || Settings.CodexEnabled));
        });
    }

    // ---- settings ----

    public override FrameworkElement CreateSettings()
    {
        var s = Settings;
        var status = Ui.Muted("");
        var claudeBox = FolderBox(s.ClaudeFolder, v => { Settings.ClaudeFolder = v; Changed(); }, @"Default: %USERPROFILE%\.claude. Use Claude Code inside WSL? Add e.g. \\wsl.localhost\Ubuntu\root\.claude — separate several folders with ;");
        var codexBox = FolderBox(s.CodexFolder, v => { Settings.CodexFolder = v; Changed(); }, @"Default: %USERPROFILE%\.codex (or CODEX_HOME)");

        var agents = Ui.Stack(
            Ui.Toggle("Claude Code", s.ClaudeEnabled, v => { Settings.ClaudeEnabled = v; Changed(); }),
            Ui.Toggle("Codex", s.CodexEnabled, v => { Settings.CodexEnabled = v; Changed(); }),
            Ui.Spacer(4),
            Ui.Toggle("Notify when a long task finishes (ran 2 min or more, then quiet for 1 min)", s.FinishNotifications,
                v => { Settings.FinishNotifications = v; SaveSettings(); }),
            Ui.Toggle("Show API-equivalent $ values", s.ShowCost, v => { Settings.ShowCost = v; SaveSettings(); NotifyUpdated(); }));

        var folders = Ui.Stack(
            Ui.Row("Claude Code folder", claudeBox, "Optional. The config folder or its projects folder."),
            Ui.Row("Codex folder", codexBox, "Optional. The Codex home or its sessions folder."));

        var about = Ui.Muted(
            "Kitbar reads only the transcript files (.jsonl) Claude Code and Codex write on this PC. Nothing is sent anywhere, " +
            "and no API keys or credential files are read. Dollar values are what the same tokens would cost at API list " +
            "prices; subscription plans are flat-rate, so treat them as value, not a bill. Codex prices are approximate.");

        var refresh = Ui.Button("Refresh now", RefreshNow);
        var root = Ui.Stack(
            Ui.Card(agents, "Agents"),
            Ui.Card(folders, "Log folders"),
            Ui.Card(Ui.Stack(Ui.Horizontal(refresh), status, Ui.Spacer(6), about)));

        return Bind(root, () => status.Text = Status());
    }

    private string Status()
    {
        if (_result is not { } r) return "Waiting for the first refresh…";
        if (r.Sources.Count == 0) return "Both agents are turned off.";
        var lines = r.Sources.Select(src => src.Found
            ? $"{AgentNames.Name(src.Agent)}: {src.Files} recent log file{(src.Files == 1 ? "" : "s")} in {string.Join(", ", src.Roots)}"
            : $"{AgentNames.Name(src.Agent)}: no logs at {string.Join(", ", src.Roots)}");
        return string.Join("\n", lines.Append($"Last refresh {r.At.ToLocalTime():HH:mm:ss}"));
    }

    private static FrameworkElement FolderBox(string value, Action<string> changed, string tip)
    {
        var box = new TextBox { Text = value, MinWidth = 220, ToolTip = tip };
        box.LostFocus += (_, _) => { var v = box.Text.Trim(); if (v != value) { value = v; changed(v); } };
        var browse = Ui.Button("…", () =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a log folder" };
            if (Directory.Exists(box.Text.Trim())) dlg.InitialDirectory = box.Text.Trim();
            if (dlg.ShowDialog() == true) { box.Text = dlg.FolderName; value = dlg.FolderName; changed(dlg.FolderName); }
        });
        browse.Margin = new Thickness(4, 0, 0, 0);
        return Ui.Horizontal(box, browse);
    }
}
