// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows.Media.Imaging;

namespace Kitbar.App.Features.Capture;

public enum SelectMode
{
    /// <summary>Drag a rectangle; a single click selects the window under the pointer; Space toggles whole display.</summary>
    Area,
    /// <summary>Click one pixel (color picker).</summary>
    Point,
}

/// <param name="X">Left edge in physical screen pixels (virtual-screen coordinates).</param>
/// <param name="Image">The selected pixels, frozen at the moment the selector opened (null for live-only uses).</param>
/// <param name="Monitor">Device name of the display the selection is on (e.g. \\.\DISPLAY1).</param>
public sealed record ScreenSelection(int X, int Y, int Width, int Height, BitmapSource? Image, string Monitor);

/// <summary>Full-screen overlay with a magnifier for choosing an area, window, display or pixel.</summary>
public static partial class RegionSelector
{
    /// <summary>Shows the selector on every display. Returns null when cancelled (Esc / right-click).</summary>
    public static Task<ScreenSelection?> SelectAsync(SelectMode mode, string hint) => SelectCoreAsync(mode, hint);
}
