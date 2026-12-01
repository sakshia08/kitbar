// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;

namespace Kitbar.Core.Color;

public sealed record ColorFormat(string Label, string Value);

/// <summary>Text forms of a color for the color picker.</summary>
public static class ColorFormats
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Hex(byte r, byte g, byte b) => $"#{r:X2}{g:X2}{b:X2}";
    public static string Rgb(byte r, byte g, byte b) => $"rgb({r}, {g}, {b})";

    public static string Hsl(byte r, byte g, byte b)
    {
        double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf)), min = Math.Min(rf, Math.Min(gf, bf));
        double l = (max + min) / 2, h = 0, s = 0;
        double d = max - min;
        if (d > 1e-9)
        {
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            if (max == rf) h = (gf - bf) / d + (gf < bf ? 6 : 0);
            else if (max == gf) h = (bf - rf) / d + 2;
            else h = (rf - gf) / d + 4;
            h *= 60;
        }
        return $"hsl({Math.Round(h) % 360:0}, {Math.Round(s * 100):0}%, {Math.Round(l * 100):0}%)";
    }

    public static IReadOnlyList<ColorFormat> All(byte r, byte g, byte b) =>
    [
        new("HEX", Hex(r, g, b)),
        new("RGB", Rgb(r, g, b)),
        new("HSL", Hsl(r, g, b)),
        new("WPF", $"Color.FromRgb({r}, {g}, {b})"),
        new("Float", string.Join(", ", new[] { r, g, b }.Select(c => (c / 255.0).ToString("0.000", Inv)))),
    ];

    /// <summary>True when dark text reads better on this color.</summary>
    public static bool IsLight(byte r, byte g, byte b) => 0.299 * r + 0.587 * g + 0.114 * b > 150;
}
