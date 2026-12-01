// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Threading;
using Kitbar.App.Features;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Kitbar.Core.Settings;

namespace Kitbar.App;

public partial class App : Application
{
    private const string InstanceName = @"Local\Kitbar.SingleInstance";
    private const string ShowEventName = @"Local\Kitbar.ShowPanel";
    private const string QuitEventName = @"Local\Kitbar.Quit";
    private const string PanelEventName = @"Local\Kitbar.OpenPanel";

    private Mutex? _instance;
    private EventWaitHandle? _showEvent;
    private EventWaitHandle? _quitEvent;
    private EventWaitHandle? _panelEvent;
    private MessageWindow? _messages;
    private ClipboardMonitor? _clipboard;
    private InputHookThread? _hookThread;
    private KeyboardHook? _keyboard;
    private MouseHook? _mouse;
    private TrayIcon? _tray;
    private FeatureHost? _host;
    private SettingsStore? _settings;
    private PanelWindow? _panel;
    private SettingsWindow? _settingsWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var exeDir = AppContext.BaseDirectory;
        var settingsPath = SettingsStore.DefaultPath(exeDir);
        bool firstRun = !File.Exists(settingsPath);
        Log.Init(Path.GetDirectoryName(settingsPath)!);

        if (e.Args.Contains("--quit") && !Mutex.TryOpenExisting(InstanceName, out _)) { Shutdown(); return; }

        if (e.Args.Contains("--diagnose")) // works alongside a running copy
        {
            Shutdown(Diagnostics.Run());
            return;
        }

        _instance = new Mutex(true, InstanceName, out bool first);
        if (!first)
        {
            // Already running: ask that copy to open its settings (or quit), then leave.
            var signal = e.Args.Contains("--quit") ? QuitEventName : e.Args.Contains("--panel") ? PanelEventName : ShowEventName;
            try { EventWaitHandle.OpenExisting(signal).Set(); } catch (WaitHandleCannotBeOpenedException) { }
            Shutdown();
            return;
        }

        _settings = new SettingsStore(settingsPath);
        Log.Info($"{AppInfo.Name} {AppInfo.Version} starting; settings at {settingsPath}");

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Unhandled UI exception", args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log.Error("Unhandled exception", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) => { Log.Error("Unobserved task exception", args.Exception); args.SetObserved(); };

        Theme.Install(this);
        _messages = new MessageWindow();
        _clipboard = new ClipboardMonitor(_messages);
        _hookThread = new InputHookThread();
        _keyboard = new KeyboardHook(_hookThread);
        _mouse = new MouseHook(_hookThread);
        _tray = new TrayIcon();

        var ctx = new FeatureContext(_settings, new HotkeyService(_messages), _keyboard, _mouse, _clipboard, _tray, Dispatcher, _settings.Directory);
        _host = new FeatureHost(ctx, ModuleRegistry.Factories);
        ctx.Running = () => _host.Running;
        _host.Sync();
        if (firstRun) _settings.Save();

        _panel = new PanelWindow(_host, _settings, () => OpenSettings());
        _tray.LeftClick += () => _panel.Toggle();
        _tray.SettingsRequested += () => OpenSettings();
        _tray.QuitRequested += Quit;

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) => Dispatcher.BeginInvoke(() => OpenSettings()), null, -1, executeOnlyOnce: false);
        _panelEvent = new EventWaitHandle(false, EventResetMode.AutoReset, PanelEventName);
        ThreadPool.RegisterWaitForSingleObject(_panelEvent, (_, _) => Dispatcher.BeginInvoke(() => { if (!_panel!.IsVisible) _panel.Toggle(); }), null, -1, executeOnlyOnce: false);
        _quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
        ThreadPool.RegisterWaitForSingleObject(_quitEvent, (_, _) => Dispatcher.BeginInvoke(Quit), null, -1, executeOnlyOnce: true);
        if (!_settings.IsInstalled("focusFollowsMouse")) Features.Mouse.FocusFollowsMouseModule.RestoreProfileValues();

        bool background = e.Args.Contains("--background");
        if (firstRun) OpenSettings("features");
        else if (e.Args.Contains("--panel")) _panel.Toggle();
        else if (e.Args.Contains("--demo-editor")) // dev aid: the screenshot editor with a synthetic picture
            _host.Running.OfType<Features.Capture.ScreenshotModule>().FirstOrDefault()?.Edit(Features.Capture.DemoImage.Text("Annotate me: arrows, boxes, text"));
        else if (e.Args.Contains("--settings")) OpenSettings();
        else if (!background) Osd.Show($"{AppInfo.Name} is running in the tray", 2.5);
        Log.Info("Startup complete");
        MemoryTrim.Soon(10_000);
    }

    public void PanelChanged() => _panel?.MarkDirty();

    public void OpenSettings(string? page = null)
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_host!, _settings!);
            _settingsWindow.Closed += (_, _) => { _settingsWindow = null; MemoryTrim.Soon(); };
            _settingsWindow.Show();
        }
        if (page is not null) _settingsWindow.ShowPage(page);
        if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
        _settingsWindow.Activate();
    }

    private void Quit()
    {
        Log.Info("Quitting");
        _host?.StopAll();
        try { _settings?.Save(); } catch (Exception ex) { Log.Error("Save on quit failed", ex); }
        _tray?.Dispose();
        _keyboard?.Dispose();
        _mouse?.Dispose();
        _hookThread?.Dispose();
        _clipboard?.Dispose();
        _messages?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
