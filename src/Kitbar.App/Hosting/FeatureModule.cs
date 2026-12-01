// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Threading;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Kitbar.Core.Features;
using Kitbar.Core.Settings;

namespace Kitbar.App.Hosting;

/// <summary>Shared services every feature gets.</summary>
public sealed record FeatureContext(
    SettingsStore Settings,
    HotkeyService Hotkeys,
    KeyboardHook Keyboard,
    MouseHook Mouse,
    ClipboardMonitor Clipboard,
    TrayIcon Tray,
    Dispatcher Dispatcher,
    string DataDir)
{
    /// <summary>The features running right now (set once the host exists).</summary>
    public Func<IReadOnlyList<IFeatureModule>> Running { get; set; } = () => [];
}

/// <param name="Run">Receives the window that was active before the Command Bar opened.</param>
/// <param name="Id">Stable id ("micMute.toggle") so the radial menu and quick panel can keep a reference to it.</param>
public sealed record CommandItem(string Title, string Subtitle, Action<IntPtr> Run, string Kind = "Action", int Boost = 0, string? Id = null);

/// <summary>Features that offer actions to the Command Bar.</summary>
public interface ICommandProvider
{
    IEnumerable<CommandItem> Commands();
}

public interface IFeatureModule
{
    string Id { get; }
    void Start();
    void Stop();
    /// <summary>Compact controls shown in the tray panel; null for none.</summary>
    FrameworkElement? CreateTile();
    /// <summary>Settings page; null for none.</summary>
    FrameworkElement? CreateSettings();
}

/// <summary>
/// Base class: tracks hotkeys and subscriptions taken in Start and releases them in Stop,
/// so a removed feature leaves nothing running.
/// </summary>
public abstract class FeatureModule<TSettings>(FeatureContext ctx, string id) : IFeatureModule
    where TSettings : class, new()
{
    private readonly List<int> _hotkeys = new();
    private readonly List<IDisposable> _subscriptions = new();

    protected FeatureContext Ctx { get; } = ctx;
    public string Id { get; } = id;
    public FeatureDescriptor Descriptor => FeatureCatalog.Find(Id)!;
    protected TSettings Settings => Ctx.Settings.Section<TSettings>(Id);
    public bool IsRunning { get; private set; }

    public void Start()
    {
        if (IsRunning) return;
        IsRunning = true; // already true inside OnStart, so work it kicks off isn't treated as "stopped"
        try { OnStart(); }
        catch { IsRunning = false; Release(); throw; }
    }

    public void Stop()
    {
        if (!IsRunning) return;
        IsRunning = false;
        Release();
        OnStop();
    }

    private void Release()
    {
        foreach (var h in _hotkeys) Ctx.Hotkeys.Unregister(h);
        _hotkeys.Clear();
        foreach (var s in _subscriptions) s.Dispose();
        _subscriptions.Clear();
    }

    /// <summary>Re-applies settings (e.g. a changed shortcut).</summary>
    protected void Restart() { Stop(); Start(); }

    protected void SaveSettings() => Ctx.Settings.Save();

    protected void SaveAndRestart() { SaveSettings(); if (IsRunning) Restart(); }

    protected abstract void OnStart();
    protected virtual void OnStop() { }

    protected bool Hotkey(string combo, Action action)
    {
        var id = Ctx.Hotkeys.Register(combo, () => Run(action), Descriptor.Name);
        if (id is int i) { _hotkeys.Add(i); return true; }
        return false;
    }

    protected void Track(IDisposable subscription) => _subscriptions.Add(subscription);

    protected void Track(Action dispose) => _subscriptions.Add(new ActionDisposable(dispose));

    protected void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { Log.Error($"{Descriptor.Name} failed", ex); Osd.Show($"{Descriptor.Name}: {ex.Message}"); }
    }

    /// <summary>Raised when state shown in a tile or settings page changes.</summary>
    protected event Action? Updated;
    protected void NotifyUpdated() => Ctx.Dispatcher.BeginInvoke(() => Updated?.Invoke());

    /// <summary>Calls <paramref name="refresh"/> now and on every <see cref="NotifyUpdated"/> while the element is on screen.</summary>
    protected T Bind<T>(T element, Action refresh) where T : FrameworkElement
    {
        element.Loaded += (_, _) => { Updated -= refresh; Updated += refresh; refresh(); };
        element.Unloaded += (_, _) => Updated -= refresh;
        return element;
    }

    public virtual FrameworkElement? CreateTile() => null;
    public virtual FrameworkElement? CreateSettings() => null;

    private sealed class ActionDisposable(Action a) : IDisposable { public void Dispose() => a(); }
}
