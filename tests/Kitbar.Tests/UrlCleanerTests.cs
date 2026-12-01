// SPDX-License-Identifier: GPL-3.0-or-later
using Kitbar.Core.Text;

namespace Kitbar.Tests;

public class UrlCleanerTests
{
    [Theory]
    [InlineData("https://a.com/x?utm_source=t&id=5#f", "https://a.com/x?id=5#f")]
    [InlineData("https://a.com/?fbclid=1", "https://a.com/")]
    [InlineData("  https://shop.com/p?gclid=abc&utm_medium=x  ", "https://shop.com/p")]
    [InlineData("https://youtu.be/abc?si=XYZ&t=10", "https://youtu.be/abc?t=10")]
    [InlineData("http://x.org/a?UTM_Campaign=1&q=hello%20world", "http://x.org/a?q=hello%20world")]
    public void Strips_tracking_parameters(string input, string expected)
    {
        Assert.True(UrlCleaner.TryClean(input, out var cleaned));
        Assert.Equal(expected, cleaned);
    }

    [Theory]
    [InlineData("hello world")]
    [InlineData("https://a.com/x?id=5")]
    [InlineData("https://a.com/")]
    [InlineData("see https://a.com/?utm_source=x for more")]
    [InlineData("ftp://a.com/?utm_source=x")]
    [InlineData("")]
    public void Leaves_other_text_alone(string input)
    {
        Assert.False(UrlCleaner.TryClean(input, out var cleaned));
        Assert.Equal(input, cleaned);
    }
}
