// SPDX-License-Identifier: GPL-3.0-or-later
using Kitbar.Core.Lyrics;

namespace Kitbar.Tests;

public class LrcParserTests
{
    private const string Sample = """
        [ar:Someone]
        [ti:Song]
        [00:01.50]First line
        [00:05.00][00:20.00]Chorus
        [00:10.250]Second line
        [01:02]Late line
        not a lyric
        [00:12.00]
        """;

    [Fact]
    public void Parses_and_sorts_timed_lines_including_repeats()
    {
        var lines = LrcParser.Parse(Sample);
        Assert.Equal(["First line", "Chorus", "Second line", "", "Chorus", "Late line"], lines.Select(l => l.Text));
        Assert.Equal(TimeSpan.FromMilliseconds(10250), lines[2].At);
        Assert.Equal(TimeSpan.FromSeconds(62), lines[^1].At);
    }

    [Fact]
    public void Finds_the_line_at_a_position()
    {
        var lines = LrcParser.Parse(Sample);
        Assert.Equal(-1, LrcParser.IndexAt(lines, TimeSpan.FromSeconds(1)));
        Assert.Equal(0, LrcParser.IndexAt(lines, TimeSpan.FromSeconds(2)));
        Assert.Equal(1, LrcParser.IndexAt(lines, TimeSpan.FromSeconds(5)));
        Assert.Equal(5, LrcParser.IndexAt(lines, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void Garbage_gives_no_lines()
    {
        Assert.Empty(LrcParser.Parse(""));
        Assert.Empty(LrcParser.Parse("hello\n[xx:yy]nope"));
    }
}
