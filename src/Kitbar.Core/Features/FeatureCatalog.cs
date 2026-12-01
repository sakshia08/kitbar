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
        new("windowLayout", FeatureGroup.WindowsDock, "Window layout", "Snap cycling, Alt+drag move/resize, restore positions"),
        new("alwaysOnTop", FeatureGroup.WindowsDock, "Always on top", "Pin any window above the others"),

        // Mouse & keyboard
        new("scrollHorizontal", FeatureGroup.MouseKeyboard, "Sideways scroll", "Hold a key to scroll horizontally with the wheel"),
        new("focusFollowsMouse", FeatureGroup.MouseKeyboard, "Focus follows mouse", "Focus the window under the pointer after a pause"),
        new("smoothScroll", FeatureGroup.MouseKeyboard, "Smooth scrolling", "Animated, gliding mouse wheel scrolling"),
        new("linearScroll", FeatureGroup.MouseKeyboard, "Linear scrolling", "Every wheel notch scrolls the same distance"),
        new("mouseButtonShortcuts", FeatureGroup.MouseKeyboard, "Mouse button shortcuts", "Extra mouse buttons press key combos"),
        new("textSnippets", FeatureGroup.MouseKeyboard, "Text snippets", "Short triggers expand into full text", Now),
        new("quitProtection", FeatureGroup.MouseKeyboard, "Quit protection", "Hold Alt+F4 to close, so stray presses do nothing", Now, InstalledByDefault: false),

        // Clipboard & files
        new("clipboardHistory", FeatureGroup.ClipboardFiles, "Clipboard history", "Searchable history with pins (Ctrl+Alt+V)", Now),
        new("pastePlain", FeatureGroup.ClipboardFiles, "Paste as plain text", "Paste without formatting (Ctrl+Alt+Shift+V)", Now),
        new("urlCleaner", FeatureGroup.ClipboardFiles, "Clean URL", "Copied links lose tracking parameters", Now),
        new("shelf", FeatureGroup.ClipboardFiles, "Shelf", "Park files, text and links, drop them later"),

        // Sound
        new("mixer", FeatureGroup.Sound, "Volume mixer", "Per-app volume with pinning and ordering"),
        new("soundOutputSwitcher", FeatureGroup.Sound, "Output switcher", "Cycle speakers/headphones (Ctrl+Alt+O)", Now),
        new("audioPriority", FeatureGroup.Sound, "Device priority", "Always use your preferred audio devices"),
        new("micMute", FeatureGroup.Sound, "Mute microphone", "Mute every mic from anywhere (Ctrl+Alt+M)", Now),

        // Energy & display
        new("keepAwake", FeatureGroup.EnergyDisplay, "Keep awake", "Stop the PC from sleeping, on demand or on a timer", Now),
        new("displays", FeatureGroup.EnergyDisplay, "Displays", "Brightness for every monitor, external ones too"),
        new("bluetoothSleep", FeatureGroup.EnergyDisplay, "Bluetooth on sleep", "Bluetooth off during sleep, back on wake"),

        // Tools
        new("quickPanel", FeatureGroup.Tools, "Quick panel", "Floating palette of favorite tools"),
        new("quickToggles", FeatureGroup.Tools, "Quick toggles", "Dark mode, hide desktop icons, empty Recycle Bin, lock…", Now),
        new("quitApps", FeatureGroup.Tools, "Quit apps", "Quit open apps one by one, all, or all but the front one"),
        new("colorPicker", FeatureGroup.Tools, "Color picker", "Pick any color on screen"),
        new("screenOCR", FeatureGroup.Tools, "Copy text from screen", "Offline text recognition and QR reading"),
        new("cleaningMode", FeatureGroup.Tools, "Cleaning mode", "Lock keyboard and screen while you wipe them"),
        new("mediaTools", FeatureGroup.Tools, "Media", "Compress videos and images, make GIFs"),
        new("cleaner", FeatureGroup.Tools, "Cleaner", "Clear caches and junk files"),
        new("uninstaller", FeatureGroup.Tools, "Uninstaller", "Remove apps and their leftovers"),
        new("winget", FeatureGroup.Tools, "App manager", "Search, install and update apps with winget"),
        new("screenshot", FeatureGroup.Tools, "Screenshot", "Capture and annotate"),
        new("screenRecorder", FeatureGroup.Tools, "Screen recording", "Record, then trim, zoom and blur"),
        new("cameraPreview", FeatureGroup.Tools, "Camera preview", "Floating camera mirror"),
        new("radialMenu", FeatureGroup.Tools, "Radial menu", "Wheel of actions around the pointer"),
        new("scratchpad", FeatureGroup.Tools, "Scratchpad", "Floating notes that save themselves", Now),
        new("commandBar", FeatureGroup.Tools, "Command Bar", "One field to find and run everything"),
        new("wallpaper", FeatureGroup.Tools, "Wallpaper", "Pick a wallpaper quickly"),
        new("killProcess", FeatureGroup.Tools, "Kill process", "Search processes and force-kill them", Now),
        new("portManager", FeatureGroup.Tools, "Port manager", "See listening ports and stop their owners", Now),

        // Dynamic Island
        new("island", FeatureGroup.Island, "Dynamic Island", "Music and tools in a pill at the top of the screen"),
        new("islandCalendar", FeatureGroup.Island, "Calendar", "Month view and upcoming events"),
        new("islandNotifications", FeatureGroup.Island, "Notifications", "New notifications appear in the Island"),
        new("islandGestures", FeatureGroup.Island, "Gestures", "Scroll to open, swipe to change tracks"),
        new("islandTimer", FeatureGroup.Island, "Timer", "Timers, stopwatch and focus sessions"),
        new("islandAccessories", FeatureGroup.Island, "Accessory alerts", "Bluetooth battery levels and low-battery warning"),
        new("islandLyrics", FeatureGroup.Island, "Lyrics", "Lyrics of the current song"),
        new("islandEqualizer", FeatureGroup.Island, "Bars follow the music", "Bars move with the sound"),
        new("islandDownloads", FeatureGroup.Island, "Downloads", "Files arriving in a folder"),
        new("islandAgents", FeatureGroup.Island, "AI agents", "Claude, Codex and Copilot usage and live work"),
        new("islandWatch", FeatureGroup.Island, "Watch", "Turn part of a window into a live tile"),
        new("islandCompanion", FeatureGroup.Island, "Companion", "A small friend that reacts to your PC"),

        // System monitor
        new("monitorCPU", FeatureGroup.Monitor, "CPU", "Usage and temperature"),
        new("monitorGPU", FeatureGroup.Monitor, "GPU", "Usage and temperature"),
        new("monitorMemory", FeatureGroup.Monitor, "Memory", "Usage and pressure"),
        new("monitorNetwork", FeatureGroup.Monitor, "Network", "Speed, totals and IP"),
        new("monitorDisk", FeatureGroup.Monitor, "Disks", "Space and activity"),
        new("monitorPower", FeatureGroup.Monitor, "Power", "Battery, health and charging"),
        new("connectedDevices", FeatureGroup.Monitor, "Connected devices", "Count of USB peripherals"),

        // Windows extras
        new("startupManager", FeatureGroup.WindowsExtras, "Startup apps", "Turn startup apps on or off"),
        new("browserPicker", FeatureGroup.WindowsExtras, "Browser picker", "Choose which browser opens each link"),
        new("eyeGuard", FeatureGroup.WindowsExtras, "Break reminders", "Scheduled breaks that block the screen"),
        new("instantDesktops", FeatureGroup.WindowsExtras, "Instant desktops", "Switch virtual desktops without animation"),
        new("hostsEditor", FeatureGroup.WindowsExtras, "Hosts & env editor", "Edit hosts file and environment variables"),
    ];

    public static FeatureDescriptor? Find(string id) => All.FirstOrDefault(f => f.Id == id);
}
