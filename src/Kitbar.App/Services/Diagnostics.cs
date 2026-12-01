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
        foreach (var make in new Func<Features.Monitor.MetricSource>[]
                 { () => new Features.Monitor.CpuSource(), () => new Features.Monitor.GpuSource(), () => new Features.Monitor.MemorySource(),
                   () => new Features.Monitor.NetworkSource(), () => new Features.Monitor.DiskSource(), () => new Features.Monitor.PowerSource(),
                   () => new Features.Monitor.ConnectedDevicesSource() })
        {
            using var source = make();
            Check("monitor " + source.Title, () =>
            {
                source.Sample();
                Thread.Sleep(1000);
                var r = source.Sample();
                return $"{r.Value} | {r.Detail}";
            });
        }
        Check("displays", () =>
        {
            var (screens, handles) = Features.Display.DisplaysModule.Scan();
            if (handles.Length > 0) Interop.Native.DestroyPhysicalMonitors((uint)handles.Length, handles);
            return string.Join(" | ", screens.Select(s => $"{s.Name} ({(s.Physical != IntPtr.Zero ? "DDC/CI" : s.WmiInstance is not null ? "laptop panel" : "overlay only")}, {s.Level}%)"));
        });
        Check("open windows", () => $"{Features.CommandBar.WindowList.Read().Count} switchable windows");
        Check("calculator", () => Kitbar.Core.Commands.Calculator.TryEvaluate("2+3*4", out var v) ? $"2+3*4 = {v}" : throw new InvalidOperationException("calc failed"));
        Check("screen capture", () =>
        {
            var img = Features.Capture.ScreenCapture.Capture(0, 0, 64, 48); // size check only; pixels are not kept
            return $"{img.PixelWidth}x{img.PixelHeight} captured";
        });
        Check("text recognition (OCR)", () =>
        {
            var image = Features.Capture.DemoImage.Text("Hello Kitbar 2026");
            var outcome = Task.Run(() => Features.Capture.TextRecognizer.RecognizeAsync(image)).GetAwaiter().GetResult();
            return outcome.Text is { } t ? $"read \"{t}\"" : throw new InvalidOperationException(outcome.Problem);
        });
        Check("QR codes", () =>
        {
            var text = Features.Capture.TextRecognizer.DecodeBarcode(Features.Capture.DemoImage.Qr("https://example.com/kitbar"));
            return text == "https://example.com/kitbar" ? "round-trip OK" : throw new InvalidOperationException($"decoded '{text}'");
        });
        Log.Info($"[diagnose] finished with {failures} failure(s)");
        return failures;
    }
}
