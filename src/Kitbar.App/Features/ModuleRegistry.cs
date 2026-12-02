// SPDX-License-Identifier: GPL-3.0-or-later
using Kitbar.App.Features.Camera;
using Kitbar.App.Features.Capture;
using Kitbar.App.Features.Clipboard;
using Kitbar.App.Features.Launcher;
using Kitbar.App.Features.CommandBar;
using Kitbar.App.Features.Display;
using Kitbar.App.Features.Energy;
using Kitbar.App.Features.KeyboardTools;
using Kitbar.App.Features.Monitor;
using Kitbar.App.Features.Mouse;
using Kitbar.App.Features.Windows;
using Kitbar.App.Features.Sound;
using Kitbar.App.Features.Tools;
using Kitbar.App.Hosting;

namespace Kitbar.App.Features;

/// <summary>Every feature that can run today. Catalog entries without a factory show as "coming soon".</summary>
public static class ModuleRegistry
{
    public static IReadOnlyDictionary<string, Func<FeatureContext, IFeatureModule>> Factories { get; } =
        new Dictionary<string, Func<FeatureContext, IFeatureModule>>
        {
            ["commandBar"] = c => new CommandBarModule(c),
            ["radialMenu"] = c => new RadialMenuModule(c),
            ["quickPanel"] = c => new QuickPanelModule(c),
            ["shelf"] = c => new ShelfModule(c),
            ["screenshot"] = c => new ScreenshotModule(c),
            ["screenOCR"] = c => new ScreenTextModule(c),
            ["colorPicker"] = c => new ColorPickerModule(c),
            ["cameraPreview"] = c => new CameraPreviewModule(c),
            ["quitApps"] = c => new QuitAppsModule(c),
            ["cleaningMode"] = c => new CleaningModeModule(c),
            ["wallpaper"] = c => new WallpaperModule(c),
            ["winget"] = c => new Kitbar.App.Features.Apps.WingetModule(c),
            ["uninstaller"] = c => new Kitbar.App.Features.Apps.UninstallerModule(c),
            ["cleaner"] = c => new Kitbar.App.Features.Apps.CleanerModule(c),
            ["startupManager"] = c => new Kitbar.App.Features.Apps.StartupManagerModule(c),
            ["island"] = c => new Kitbar.App.Features.Island.IslandModule(c),
            ["islandCalendar"] = c => new Kitbar.App.Features.Island.Calendar.IslandCalendarModule(c),
            ["islandAgents"] = c => new Kitbar.App.Features.Island.Agents.IslandAgentsModule(c),
            ["islandDownloads"] = c => new Kitbar.App.Features.Island.Downloads.IslandDownloadsModule(c),
            ["islandAccessories"] = c => new Kitbar.App.Features.Island.Accessories.IslandAccessoriesModule(c),
            ["islandWatch"] = c => new Kitbar.App.Features.Island.Watch.IslandWatchModule(c),
            ["islandTimer"] = c => new Kitbar.App.Features.Island.Timer.IslandTimerModule(c),
            ["islandLyrics"] = c => new Kitbar.App.Features.Island.Extras.IslandLyricsModule(c),
            ["islandGestures"] = c => new Kitbar.App.Features.Island.Extras.IslandGesturesModule(c),
            ["islandEqualizer"] = c => new Kitbar.App.Features.Island.Extras.IslandEqualizerModule(c),
            ["islandCompanion"] = c => new Kitbar.App.Features.Island.Extras.IslandCompanionModule(c),
            ["screenRecorder"] = c => new Kitbar.App.Features.Recorder.ScreenRecorderModule(c),
            ["mediaTools"] = c => new Kitbar.App.Features.MediaTools.MediaToolsModule(c),
            ["windowLayout"] = c => new WindowLayoutModule(c),
            ["scrollHorizontal"] = c => new ScrollHorizontalModule(c), // before smooth scrolling: first handler wins
            ["smoothScroll"] = c => new SmoothScrollModule(c),
            ["mouseButtonShortcuts"] = c => new MouseButtonsModule(c),
            ["focusFollowsMouse"] = c => new FocusFollowsMouseModule(c),
            ["mixer"] = c => new VolumeMixerModule(c),
            ["audioPriority"] = c => new DevicePriorityModule(c),
            ["keepAwake"] = c => new KeepAwakeModule(c),
            ["displays"] = c => new DisplaysModule(c),
            ["urlCleaner"] = c => new UrlCleanerModule(c),
            ["pastePlain"] = c => new PastePlainModule(c),
            ["clipboardHistory"] = c => new ClipboardHistoryModule(c),
            ["textSnippets"] = c => new TextSnippetsModule(c),
            ["quitProtection"] = c => new QuitProtectionModule(c),
            ["micMute"] = c => new MicMuteModule(c),
            ["soundOutputSwitcher"] = c => new OutputSwitcherModule(c),
            ["quickToggles"] = c => new QuickTogglesModule(c),
            ["scratchpad"] = c => new ScratchpadModule(c),
            ["killProcess"] = c => new KillProcessModule(c),
            ["portManager"] = c => new PortManagerModule(c),
            ["monitorCPU"] = c => new MonitorModule(c, "monitorCPU", () => new CpuSource()),
            ["monitorGPU"] = c => new MonitorModule(c, "monitorGPU", () => new GpuSource()),
            ["monitorMemory"] = c => new MonitorModule(c, "monitorMemory", () => new MemorySource()),
            ["monitorNetwork"] = c => new MonitorModule(c, "monitorNetwork", () => new NetworkSource()),
            ["monitorDisk"] = c => new MonitorModule(c, "monitorDisk", () => new DiskSource()),
            ["monitorPower"] = c => new MonitorModule(c, "monitorPower", () => new PowerSource()),
            ["connectedDevices"] = c => new MonitorModule(c, "connectedDevices", () => new ConnectedDevicesSource()),
        };
}
