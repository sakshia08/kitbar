// SPDX-License-Identifier: GPL-3.0-or-later
using Kitbar.Core.Color;

namespace Kitbar.Tests;

public class ColorFormatsTests
{
    [Fact]
    public void Hex_and_rgb() 
    {
        Assert.Equal("#1E90FF", ColorFormats.Hex(30, 144, 255));
        Assert.Equal("rgb(30, 144, 255)", ColorFormats.Rgb(30, 144, 255));
    }

    [Theory]
    [InlineData(255, 0, 0, "hsl(0, 100%, 50%)")]
    [InlineData(0, 0, 0, "hsl(0, 0%, 0%)")]
    [InlineData(255, 255, 255, "hsl(0, 0%, 100%)")]
    [InlineData(30, 144, 255, "hsl(210, 100%, 56%)")]
    [InlineData(128, 128, 0, "hsl(60, 100%, 25%)")]
    public void Hsl(byte r, byte g, byte b, string expected) => Assert.Equal(expected, ColorFormats.Hsl(r, g, b));

    [Fact]
    public void All_formats_are_listed_with_labels()
    {
        var all = ColorFormats.All(30, 144, 255);
        Assert.Equal(["HEX", "RGB", "HSL", "WPF", "Float"], all.Select(f => f.Label));
        Assert.Equal("Color.FromRgb(30, 144, 255)", all.Single(f => f.Label == "WPF").Value);
        Assert.Equal("0.118, 0.565, 1.000", all.Single(f => f.Label == "Float").Value);
    }

    [Fact]
    public void Readable_text_color_on_swatch()
    {
        Assert.True(ColorFormats.IsLight(255, 255, 200));
        Assert.False(ColorFormats.IsLight(20, 20, 80));
    }
}
