// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Kitbar.Core.Audio;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Kitbar.App.Features.Sound;

public sealed class KnownDevice
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class DevicePrioritySettings
{
    /// <summary>Most preferred first.</summary>
    public List<KnownDevice> Outputs { get; set; } = [];
    public List<KnownDevice> Inputs { get; set; } = [];
    public bool SwitchCommunications { get; set; } = true;
}

/// <summary>
/// When devices are plugged in or removed, switches to the highest-priority one present.
/// It never reacts to a manual default change, so it doesn't fight you.
/// </summary>
public sealed class DevicePriorityModule(FeatureContext ctx) : FeatureModule<DevicePrioritySettings>(ctx, "audioPriority")
{
    private MMDeviceEnumerator? _enumerator;
    private Notifications? _client;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(800) };
    private readonly Dictionary<DataFlow, HashSet<string>> _lastPresent = new();
    private readonly Dictionary<DataFlow, string?> _lastDefault = new();

    protected override void OnStart()
    {
        Remember();
        foreach (var flow in new[] { DataFlow.Render, DataFlow.Capture })
        {
            _lastPresent[flow] = AudioDevices.List(flow).Select(d => d.Id).ToHashSet();
            _lastDefault[flow] = AudioDevices.DefaultId(flow);
        }
        _debounce.Tick += OnDebounce;
        _enumerator = new MMDeviceEnumerator();
        _client = new Notifications(() => Ctx.Dispatcher.BeginInvoke(() => { _debounce.Stop(); _debounce.Start(); }));
        _enumerator.RegisterEndpointNotificationCallback(_client);
    }

    protected override void OnStop()
    {
        _debounce.Stop();
        _debounce.Tick -= OnDebounce;
        if (_enumerator is not null && _client is not null)
        {
            try { _enumerator.UnregisterEndpointNotificationCallback(_client); } catch (COMException) { }
        }
        _enumerator?.Dispose();
        _enumerator = null;
        _client = null;
    }

    private void OnDebounce(object? s, EventArgs e)
    {
        _debounce.Stop();
        Run(() => { Remember(); Enforce(force: false); });
    }

    /// <summary>Adds newly seen devices at the end of the lists (lowest priority); the current default goes first on a fresh list.</summary>
    private void Remember()
    {
        bool changed = Learn(Settings.Outputs, DataFlow.Render) | Learn(Settings.Inputs, DataFlow.Capture);
        if (changed) { SaveSettings(); NotifyUpdated(); }
    }

    private static bool Learn(List<KnownDevice> list, DataFlow flow)
    {
        var present = AudioDevices.List(flow);
        bool changed = false;
        if (list.Count == 0 && AudioDevices.DefaultId(flow) is { } def && present.FirstOrDefault(d => d.Id == def) is { } first)
        {
            list.Add(new KnownDevice { Id = first.Id, Name = first.Name });
            changed = true;
        }
        foreach (var d in present)
        {
            var known = list.FirstOrDefault(k => k.Id == d.Id);
            if (known is null) { list.Add(new KnownDevice { Id = d.Id, Name = d.Name }); changed = true; }
            else if (known.Name != d.Name) { known.Name = d.Name; changed = true; }
        }
        return changed;
    }

    /// <param name="force">Apply regardless of what changed (the "Apply now" button).</param>
    private void Enforce(bool force)
    {
        foreach (var (list, flow, label) in new[] { (Settings.Outputs, DataFlow.Render, "🔊"), (Settings.Inputs, DataFlow.Capture, "🎙") })
        {
            var present = AudioDevices.List(flow);
            var presentIds = present.Select(p => p.Id).ToHashSet();
            var before = _lastPresent.GetValueOrDefault(flow) ?? presentIds;
            _lastPresent[flow] = presentIds;
            var priority = list.Select(k => k.Id).ToList();
            var current = AudioDevices.DefaultId(flow);
            var previousDefault = _lastDefault.GetValueOrDefault(flow);
            _lastDefault[flow] = current;
            var choice = DevicePriority.Choose(priority, presentIds);
            if (choice is null || choice == current) continue;
            if (!force)
            {
                // Respect a manual choice: only act when a device ranking above the current default just arrived,
                // or the device in use went away. A monitor waking up or a re-pair of a lower device changes nothing.
                int Rank(string? id) { int i = id is null ? -1 : priority.IndexOf(id); return i < 0 ? int.MaxValue : i; }
                bool betterArrived = presentIds.Except(before).Any(id => Rank(id) < Rank(current));
                // Windows has already picked a fallback when the device in use disappears; compare with what was in use before.
                bool currentGone = current is null || (previousDefault is not null && !presentIds.Contains(previousDefault));
                if (!betterArrived && !currentGone) continue;
            }
            AudioDevices.SetDefault(choice, Settings.SwitchCommunications);
            _lastDefault[flow] = choice;
            var name = present.First(p => p.Id == choice).Name;
            Log.Info($"Device priority switched {flow} to {name}");
            Osd.Show($"{label} {name}");
        }
    }

    public override FrameworkElement CreateTile()
    {
        var text = Ui.Muted("");
        return Bind(Ui.Stack(text, Ui.Spacer(4), Ui.Button("Set priorities", () => ((App)Application.Current).OpenSettings("module:" + Id))),
            () => text.Text = $"Preferred output: {Settings.Outputs.FirstOrDefault()?.Name ?? "—"}\nPreferred mic: {Settings.Inputs.FirstOrDefault()?.Name ?? "—"}");
    }

    public override FrameworkElement CreateSettings()
    {
        var outputs = new StackPanel();
        var inputs = new StackPanel();
        void Fill()
        {
            FillList(outputs, Settings.Outputs, DataFlow.Render, Fill);
            FillList(inputs, Settings.Inputs, DataFlow.Capture, Fill);
        }
        Fill();
        return Bind(Ui.Stack(
            Ui.Muted("When a device higher in the list is connected (or the one in use is removed), it becomes the default. A device you pick yourself in Windows stays until then."),
            Ui.Spacer(10),
            Ui.Card(outputs, "Outputs (top = most preferred)"),
            Ui.Card(inputs, "Microphones (top = most preferred)"),
            Ui.Toggle("Also switch the device used for calls", Settings.SwitchCommunications, v => { Settings.SwitchCommunications = v; SaveSettings(); }),
            Ui.Spacer(),
            Ui.Button("Apply priorities now", () => Run(() => Enforce(force: true)), accent: true)), Fill);
    }

    private void FillList(StackPanel panel, List<KnownDevice> list, DataFlow flow, Action refill)
    {
        panel.Children.Clear();
        HashSet<string> present;
        try { present = AudioDevices.List(flow).Select(d => d.Id).ToHashSet(); }
        catch (Exception ex) { Log.Error("Listing devices failed", ex); present = []; }
        for (int i = 0; i < list.Count; i++)
        {
            int index = i;
            var d = list[i];
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var buttons = Ui.Horizontal(
                Ui.Button("↑", () => { Move(list, index, -1); refill(); }),
                Ui.Button("↓", () => { Move(list, index, +1); refill(); }),
                Ui.Button("Forget", () => { list.RemoveAt(index); SaveSettings(); refill(); }));
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(buttons);
            row.Children.Add(Ui.Label($"{index + 1}. {d.Name}{(present.Contains(d.Id) ? "" : "  (not connected)")}"));
            panel.Children.Add(row);
        }
        if (list.Count == 0) panel.Children.Add(Ui.Muted("No devices seen yet."));
    }

    private void Move(List<KnownDevice> list, int index, int delta)
    {
        int target = index + delta;
        if (target < 0 || target >= list.Count) return;
        (list[index], list[target]) = (list[target], list[index]);
        SaveSettings();
        NotifyUpdated();
    }

    /// <summary>Core Audio calls these on its own threads.</summary>
    private sealed class Notifications(Action changed) : IMMNotificationClient
    {
        public void OnDeviceStateChanged(string deviceId, DeviceState newState) => changed();
        public void OnDeviceAdded(string pwstrDeviceId) => changed();
        public void OnDeviceRemoved(string deviceId) => changed();
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) { } // the user's choice: leave it
        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
    }
}
