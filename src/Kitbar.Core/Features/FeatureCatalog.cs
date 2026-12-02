// SPDX-License-Identifier: GPL-3.0-or-later
namespace Kitbar.Core.Features;

public enum FeatureGroup { WindowsDock, MouseKeyboard, ClipboardFiles, Sound, EnergyDisplay, Tools, Island, Monitor, WindowsExtras }

/// <param name="Id">Stable identity persisted in settings. Never rename.</param>
/// <param name="Available">False = planned for a later phase; shown as "coming soon".</param>
public sealed record FeatureDescriptor(
    string Id, FeatureGroup Group, string Name, string Summary,
    bool Available = false, bool InstalledByDefault = true);

public static class FeatureCatalog
{
    public static string GroupTitle(FeatureGroup g) => g switch
    {
        FeatureGroup.WindowsDock => "Windows",
        FeatureGroup.MouseKeyboard => "Mouse & keyboard",
        FeatureGroup.ClipboardFiles => "Clipboard & files",
        FeatureGroup.Sound => "Sound",
        FeatureGroup.EnergyDisplay => "Energy & display",
        FeatureGroup.Tools => "Tools",
        FeatureGroup.Island => "Dynamic Island",
        FeatureGroup.Monitor => "System monitor",
        FeatureGroup.WindowsExtras => "Windows extras",
        _ => g.ToString(),
    };

    private const bool Now = true;

    public static IReadOnlyList<FeatureDescriptor> All { get; } =
    [
        // Windows
        new("switcher", FeatureGroup.WindowsDock, "App switcher", "Searchable switcher for apps and windows"),
        new("windowLayout", FeatureGroup.WindowsDock, "Window layout", "Snap shortcuts that cycle ½ ⅓ ⅔ (Ctrl+Alt+Win+arrows), optional Alt+drag move/resize", Now),
        new("alwaysOnTop", FeatureGroup.WindowsDock, "Always on top", "Pin any window above the others"),

        // Mouse & keyboard
        new("scrollHorizontal", FeatureGroup.MouseKeyboard, "Sideways scroll", "Hold a key to scroll horizontally with the wheel", Now, InstalledByDefault: false),
        new("focusFollowsMouse", FeatureGroup.MouseKeyboard, "Focus follows mouse", "Focus the window under the pointer after a pause", Now, InstalledByDefault: false),
        new("smoothScroll", FeatureGroup.MouseKeyboard, "Smooth scrolling", "Animated, gliding mouse wheel scrolling", Now, InstalledByDefault: false),
        new("mouseButtonShortcuts", FeatureGroup.MouseKeyboard, "Mouse button shortcuts", "Extra mouse buttons press key combos", Now, InstalledByDefault: false),
        new("textSnippets", FeatureGroup.MouseKeyboard, "Text snippets", "Short triggers expand into full text", Now),
        new("quitProtection", FeatureGroup.MouseKeyboard, "Quit protection", "Hold Alt+F4 to close, so stray presses do nothing", Now, InstalledByDefault: false),

        // Clipboard & files
        new("clipboardHistory", FeatureGroup.ClipboardFiles, "Clipboard history", "Searchable history with pins (Ctrl+Alt+V)", Now),
        new("pastePlain", FeatureGroup.ClipboardFiles, "Paste as plain text", "Paste without formatting (Ctrl+Alt+Shift+V)", Now),
        new("urlCleaner", FeatureGroup.ClipboardFiles, "Clean URL", "Copied links lose tracking parameters", Now),
        new("shelf", FeatureGroup.ClipboardFiles, "Shelf", "Park files, text and links; shake while dragging to open it", Now, InstalledByDefault: false),

        // Sound
        new("mixer", FeatureGroup.Sound, "Volume mixer", "Per-app volume with pinning and ordering", Now),
        new("soundOutputSwitcher", FeatureGroup.Sound, "Output switcher", "Cycle speakers/headphones (Ctrl+Alt+O)", Now),
        new("audioPriority", FeatureGroup.Sound, "Device priority", "Always use your preferred audio devices", Now, InstalledByDefault: false),
        new("micMute", FeatureGroup.Sound, "Mute microphone", "Mute every mic from anywhere (Ctrl+Alt+M)", Now),

        // Energy & display
        new("keepAwake", FeatureGroup.EnergyDisplay, "Keep awake", "Stop the PC from sleeping, on demand or on a timer", Now),
        new("displays", FeatureGroup.EnergyDisplay, "Displays", "Brightness for every monitor, external ones too (Ctrl+Alt+PgUp/PgDn)", Now),
        new("bluetoothSleep", FeatureGroup.EnergyDisplay, "Bluetooth on sleep", "Bluetooth off during sleep, back on wake"),

        // Tools
        new("quickPanel", FeatureGroup.Tools, "Quick panel", "Floating palette of favorite tools (Ctrl+Alt+Win+Q)", Now),
        new("quickToggles", FeatureGroup.Tools, "Quick toggles", "Dark mode, hide desktop icons, empty Recycle Bin, lock…", Now),
        new("quitApps", FeatureGroup.Tools, "Quit apps", "Quit open apps one by one, all, or all but the front one", Now, InstalledByDefault: false),
        new("colorPicker", FeatureGroup.Tools, "Color picker", "Pick any pixel with a magnifier; copies HEX, RGB, HSL… (Ctrl+Alt+Win+P)", Now),
        new("screenOCR", FeatureGroup.Tools, "Copy text from screen", "Copy text or QR codes from anything on screen, offline (Ctrl+Alt+Win+T)", Now),
        new("cleaningMode", FeatureGroup.Tools, "Cleaning mode", "Lock keyboard and screen while you wipe them", Now, InstalledByDefault: false),
        new("mediaTools", FeatureGroup.Tools, "Media", "Compress videos, make GIFs, convert images, extract text", Now, InstalledByDefault: false),
        new("cleaner", FeatureGroup.Tools, "Cleaner", "Clear temp files, caches and crash dumps, manually or on a schedule", Now),
        new("uninstaller", FeatureGroup.Tools, "Uninstaller", "Remove apps, then review and recycle their leftovers", Now),
        new("winget", FeatureGroup.Tools, "App manager", "Find, install and update apps with winget; tells you when updates are available", Now),
        new("screenshot", FeatureGroup.Tools, "Screenshot", "Capture an area, window or display, then annotate, copy, save or pin (Ctrl+Alt+Win+S)", Now),
        new("screenRecorder", FeatureGroup.Tools, "Screen recording", "Record an area, window or screen with sound, then trim and export MP4 or GIF (Ctrl+Alt+Win+R)", Now),
        new("cameraPreview", FeatureGroup.Tools, "Camera preview", "Floating camera mirror to check yourself before a call (Ctrl+Alt+Win+V)", Now),
        new("radialMenu", FeatureGroup.Tools, "Radial menu", "Wheel of favorite actions around the pointer (Ctrl+Alt+Win+Space)", Now, InstalledByDefault: false),
        new("scratchpad", FeatureGroup.Tools, "Scratchpad", "Floating notes that save themselves", Now),
        new("commandBar", FeatureGroup.Tools, "Command Bar", "One box to find and run everything (Ctrl+Alt+Space)", Now),
        new("wallpaper", FeatureGroup.Tools, "Wallpaper", "Pick a wallpaper quickly", Now, InstalledByDefault: false),
        new("killProcess", FeatureGroup.Tools, "Kill process", "Search processes and force-kill them", Now),
        new("portManager", FeatureGroup.Tools, "Port manager", "See listening ports and stop their owners", Now),

        // Dynamic Island
        new("island", FeatureGroup.Island, "Dynamic Island", "A pill at the top of the screen with music and live activities that opens into a panel (Ctrl+Alt+Win+O)", Now),
        new("islandCalendar", FeatureGroup.Island, "Calendar", "Month view and upcoming events from Google/Outlook/iCloud calendar links", Now, InstalledByDefault: false),
        new("islandNotifications", FeatureGroup.Island, "Notifications", "Mirror Windows notifications (needs the packaged app; later)"),
        new("islandGestures", FeatureGroup.Island, "Gestures", "Scroll to open or close the island, swipe sideways to change tracks", Now),
        new("islandTimer", FeatureGroup.Island, "Timer", "Timers, stopwatch and focus sessions", Now),
        new("islandAccessories", FeatureGroup.Island, "Accessory alerts", "Bluetooth battery levels and a warning at 20%", Now),
        new("islandLyrics", FeatureGroup.Island, "Lyrics", "Time-synced lyrics of the current song (online lookup you turn on)", Now, InstalledByDefault: false),
        new("islandEqualizer", FeatureGroup.Island, "Bars follow the music", "Bars move with the sound", Now),
        new("islandDownloads", FeatureGroup.Island, "Downloads", "Files arriving in a folder", Now),
        new("islandAgents", FeatureGroup.Island, "AI agents", "Claude Code and Codex usage, 5-hour window, API value and live work (local logs only)", Now, InstalledByDefault: false),
        new("islandWatch", FeatureGroup.Island, "Watch", "Turn part of any window into a live tile with alerts", Now, InstalledByDefault: false),
        new("islandCompanion", FeatureGroup.Island, "Companion", "A small friend that reacts to your PC", Now, InstalledByDefault: false),

        // System monitor
        new("monitorCPU", FeatureGroup.Monitor, "CPU", "Usage with a live graph", Now),
        new("monitorGPU", FeatureGroup.Monitor, "GPU", "Usage and graphics memory", Now, InstalledByDefault: false),
        new("monitorMemory", FeatureGroup.Monitor, "Memory", "Usage and pressure", Now),
        new("monitorNetwork", FeatureGroup.Monitor, "Network", "Speed, totals and IP", Now, InstalledByDefault: false),
        new("monitorDisk", FeatureGroup.Monitor, "Disks", "Space and activity", Now, InstalledByDefault: false),
        new("monitorPower", FeatureGroup.Monitor, "Power", "Battery, health and charging", Now),
        new("connectedDevices", FeatureGroup.Monitor, "Connected devices", "Count of USB peripherals", Now, InstalledByDefault: false),

        // Windows extras
        new("startupManager", FeatureGroup.WindowsExtras, "Startup apps", "Turn apps that start at sign-in on or off, like Task Manager", Now),
        new("browserPicker", FeatureGroup.WindowsExtras, "Browser picker", "Choose which browser opens each link"),
        new("eyeGuard", FeatureGroup.WindowsExtras, "Break reminders", "Scheduled breaks that block the screen"),
        new("instantDesktops", FeatureGroup.WindowsExtras, "Instant desktops", "Switch virtual desktops without animation"),
        new("hostsEditor", FeatureGroup.WindowsExtras, "Hosts & env editor", "Edit hosts file and environment variables"),
    ];

    public static FeatureDescriptor? Find(string id) => All.FirstOrDefault(f => f.Id == id);
}
