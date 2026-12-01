// SPDX-License-Identifier: GPL-3.0-or-later
using Kitbar.App.Features.Sound;
using Kitbar.App.Features.Tools;
using NAudio.CoreAudioApi;

namespace Kitbar.App.Services;

/// <summary>`Kitbar.exe --diagnose` checks the system APIs features rely on, writes results to the log and exits.</summary>
public static class Diagnostics
{
    public static int Run()
    {
        int failures = 0;
        void Check(string name, Func<string> probe)
        {
            try { Log.Info($"[diagnose] {name}: OK — {probe()}"); }
            catch (Exception ex) { failures++; Log.Error($"[diagnose] {name}: FAILED", ex); }
        }

        Check("ports", () =>
        {
            var ports = PortTable.Read();
            return $"{ports.Count} entries; sample: {string.Join(", ", ports.Take(5).Select(p => $"{p.Protocol} {p.Address}:{p.Port} pid {p.Pid}"))}";
        });
        Check("audio outputs", () => string.Join(" | ", AudioDevices.List(DataFlow.Render).Select(d => d.Name)) + $"; default={AudioDevices.DefaultId(DataFlow.Render) is not null}");
        Check("microphones", () => $"{AudioDevices.List(DataFlow.Capture).Count} found; all muted={AudioDevices.AllMicrophonesMuted()}");
        Check("processes", () => $"{System.Diagnostics.Process.GetProcesses().Length} running");
        Check("startup registration", () => $"enabled={StartupRegistration.IsEnabled}");
        Log.Info($"[diagnose] finished with {failures} failure(s)");
        return failures;
    }
}
