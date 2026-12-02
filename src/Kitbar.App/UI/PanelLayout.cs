// SPDX-License-Identifier: GPL-3.0-or-later
namespace Kitbar.App.UI;

/// <summary>Which feature cards the tray panel shows, and in what order.</summary>
public sealed class PanelSettings
{
    public const string Key = "panel";

    /// <summary>Feature ids in the order chosen by the user; features missing here follow in the default order.</summary>
    public List<string> Order { get; set; } = [];
    public List<string> Hidden { get; set; } = [.. DefaultHidden];

    /// <summary>Cards that only describe shortcuts; hidden until asked for, to keep the panel short.</summary>
    public static readonly string[] DefaultHidden =
        ["windowLayout", "pastePlain", "scrollHorizontal", "smoothScroll", "focusFollowsMouse", "mouseButtonShortcuts", "quitProtection"];

    /// <summary>Things you adjust often come first.</summary>
    public static readonly string[] DefaultOrder =
    [
        "island", "islandTimer", "mixer", "soundOutputSwitcher", "micMute", "displays", "keepAwake", "monitorCPU", "monitorMemory", "monitorGPU",
        "monitorNetwork", "monitorDisk", "monitorPower", "connectedDevices", "quickToggles", "commandBar", "clipboardHistory",
        "screenshot", "screenOCR", "colorPicker", "screenRecorder", "cameraPreview", "quickPanel", "radialMenu", "shelf", "mediaTools",
        "scratchpad", "textSnippets", "audioPriority", "killProcess", "portManager",
        "winget", "uninstaller", "cleaner", "startupManager", "quitApps", "cleaningMode", "wallpaper",
    ];

    public IEnumerable<string> Sort(IEnumerable<string> ids)
    {
        int Rank(string id)
        {
            int user = Order.IndexOf(id);
            if (user >= 0) return user;
            int def = Array.IndexOf(DefaultOrder, id);
            return 1000 + (def >= 0 ? def : 500);
        }
        return ids.OrderBy(Rank);
    }
}
