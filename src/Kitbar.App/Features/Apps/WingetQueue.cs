// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows.Threading;
using Kitbar.App.Services;
using Kitbar.Core.Packages;

namespace Kitbar.App.Features.Apps;

public enum WingetJobKind { Install, Upgrade, Uninstall }

public enum WingetJobState { Queued, Running, Done, Failed, Cancelled }

/// <summary>One install / upgrade / uninstall. Only touched on the UI thread.</summary>
public sealed class WingetJob(WingetJobKind kind, WingetPackage package)
{
    public WingetJobKind Kind { get; } = kind;
    public WingetPackage Package { get; } = package;
    public WingetJobState State { get; internal set; } = WingetJobState.Queued;
    /// <summary>Error line when failed, last output line while running.</summary>
    public string Message { get; internal set; } = "";
    public bool NeedsRestart { get; internal set; }

    public string Verb => Kind switch
    {
        WingetJobKind.Install => "Installing", WingetJobKind.Upgrade => "Updating", _ => "Uninstalling",
    };

    /// <summary>Short text for a list's Status column.</summary>
    public string StatusText => State switch
    {
        WingetJobState.Queued => "Queued",
        WingetJobState.Running => Verb + "…",
        WingetJobState.Done => (Kind switch { WingetJobKind.Install => "Installed", WingetJobKind.Upgrade => "Updated", _ => "Uninstalled" })
                               + (NeedsRestart ? " (restart to finish)" : ""),
        WingetJobState.Cancelled => "Cancelled",
        _ => "Failed: " + Message,
    };
}

/// <summary>
/// Runs winget changes one at a time, in order. Lives in the module, so work continues when the window closes.
/// Call everything on the UI thread; events are raised there too.
/// </summary>
public sealed class WingetQueue(Dispatcher dispatcher)
{
    private const int KeepFinished = 100;
    private readonly List<WingetJob> _jobs = [];
    private readonly List<string> _log = [];
    private CancellationTokenSource? _current;
    private bool _pumping;

    /// <summary>A job was added or changed state.</summary>
    public event Action? Changed;
    /// <summary>The running job printed a line.</summary>
    public event Action<WingetJob, string>? Output;
    public event Action<WingetJob>? Finished;

    public IReadOnlyList<WingetJob> Jobs => _jobs;
    public IReadOnlyList<string> LogLines => _log;
    public WingetJob? Current => _jobs.FirstOrDefault(j => j.State == WingetJobState.Running);
    public int QueuedCount => _jobs.Count(j => j.State == WingetJobState.Queued);
    public bool IsBusy => _jobs.Any(j => j.State is WingetJobState.Running or WingetJobState.Queued);

    /// <summary>The newest job for a package, if any.</summary>
    public WingetJob? Latest(string id) => _jobs.LastOrDefault(j => j.Package.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Adds a job unless the same change is already waiting or running.</summary>
    public WingetJob Enqueue(WingetJobKind kind, WingetPackage package)
    {
        dispatcher.VerifyAccess();
        var existing = _jobs.FirstOrDefault(j => j.Kind == kind && j.State is WingetJobState.Queued or WingetJobState.Running &&
                                                 j.Package.Id.Equals(package.Id, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;
        var job = new WingetJob(kind, package);
        if (package.IdTruncated)
        {
            // Never act on a partial Id: it could match a different package.
            job.State = WingetJobState.Failed;
            job.Message = WingetClient.TruncatedIdMessage(package.Name);
            _jobs.Add(job);
            RaiseChanged();
            return job;
        }
        _jobs.Add(job);
        Trim();
        RaiseChanged();
        Pump();
        return job;
    }

    /// <summary>Drops jobs that haven't started.</summary>
    public void CancelQueued()
    {
        foreach (var j in _jobs.Where(j => j.State == WingetJobState.Queued)) j.State = WingetJobState.Cancelled;
        RaiseChanged();
    }

    /// <summary>Kills the running winget (and the installer it started).</summary>
    public void StopCurrent() => _current?.Cancel();

    /// <summary>Stops everything (feature turned off).</summary>
    public void Shutdown()
    {
        CancelQueued();
        StopCurrent();
    }

    private void Trim()
    {
        var finished = _jobs.Where(j => j.State is not (WingetJobState.Queued or WingetJobState.Running)).ToList();
        foreach (var j in finished.Take(Math.Max(0, finished.Count - KeepFinished))) _jobs.Remove(j);
    }

    private void AddLog(string line)
    {
        _log.Add(line);
        if (_log.Count > 600) _log.RemoveRange(0, _log.Count - 500);
    }

    // Event handlers belong to the module and window; a bug in one must not take the queue (or the app) down.
    private static void Safe(Action? raise, string what)
    {
        if (raise is null) return;
        try { raise(); }
        catch (Exception ex) { Log.Error($"winget queue: {what} handler failed", ex); }
    }

    private void RaiseChanged() => Safe(Changed, "Changed");

    private async void Pump()
    {
        if (_pumping) return;
        _pumping = true;
        try
        {
            await PumpAsync();
        }
        catch (Exception ex)
        {
            Log.Error("winget queue stopped unexpectedly", ex);
            foreach (var j in _jobs.Where(j => j.State == WingetJobState.Running)) { j.State = WingetJobState.Failed; j.Message = ex.Message; }
            _current = null;
        }
        finally { _pumping = false; }
    }

    private async Task PumpAsync()
    {
        {
            while (_jobs.FirstOrDefault(j => j.State == WingetJobState.Queued) is { } job)
            {
                job.State = WingetJobState.Running;
                job.Message = "Starting winget…";
                AddLog($"— {job.Verb} {job.Package.Name} ({job.Package.Id})");
                RaiseChanged();
                using var cts = new CancellationTokenSource();
                _current = cts;
                void OnLine(string line) => dispatcher.BeginInvoke(() =>
                {
                    if (job.State != WingetJobState.Running) return;
                    job.Message = line.Length > 160 ? line[..160] + "…" : line;
                    if (!line.Contains('█') && !line.Contains('▒')) AddLog(line); // progress bars only go to the status line
                    Safe(Output is { } o ? () => o(job, job.Message) : null, "Output");
                });
                try
                {
                    var id = job.Package.Id;
                    var source = job.Package.Source;
                    var r = await Task.Run(() => job.Kind switch
                    {
                        WingetJobKind.Install => WingetClient.InstallAsync(id, source, OnLine, cts.Token),
                        WingetJobKind.Upgrade => WingetClient.UpgradeAsync(id, source, OnLine, cts.Token),
                        _ => WingetClient.UninstallAsync(id, OnLine, cts.Token),
                    });
                    job.State = r.Ok ? WingetJobState.Done : WingetJobState.Failed;
                    job.NeedsRestart = r.NeedsRestart;
                    job.Message = r.Ok ? "" : r.Error;
                    AddLog(r.Ok ? $"— Done: {job.Package.Name}" : $"— Failed: {job.Package.Name}: {r.Error}");
                }
                catch (OperationCanceledException)
                {
                    job.State = WingetJobState.Cancelled;
                    job.Message = "";
                    AddLog($"— Stopped: {job.Package.Name}");
                }
                catch (Exception ex)
                {
                    Log.Error($"winget {job.Kind} {job.Package.Id} failed", ex);
                    job.State = WingetJobState.Failed;
                    job.Message = ex.Message;
                    AddLog($"— Failed: {job.Package.Name}: {ex.Message}");
                }
                finally { _current = null; }
                Safe(Finished is { } f ? () => f(job) : null, "Finished");
                RaiseChanged();
            }
        }
    }
}
