// SPDX-License-Identifier: GPL-3.0-or-later
using Kitbar.Core.Commands;

namespace Kitbar.Tests;

public class CalculatorTests
{
    [Theory]
    [InlineData("2+3*4", 14)]
    [InlineData("(2+3)*4", 20)]
    [InlineData("2^3^2", 512)]
    [InlineData("-3^2", -9)]
    [InlineData("10 % 3", 1)]
    [InlineData("sqrt(16)+1", 5)]
    [InlineData("2 x 3", 6)]
    [InlineData("2 × 3", 6)]
    [InlineData("9 ÷ 3", 3)]
    [InlineData("20% of 150", 30)]
    [InlineData(".5 + 3.5", 4)]
    [InlineData("ABS(-2) * 2", 4)]
    [InlineData("log(1000)", 3)]
    [InlineData("ln(e)", 1)]
    [InlineData("floor(2.7) + ceil(2.1) + round(2.5)", 8)]
    [InlineData("-(2+3)", -5)]
    public void Evaluates_expressions(string input, double expected)
    {
        Assert.True(Calculator.TryEvaluate(input, out var result));
        Assert.Equal(expected, result, 9);
    }

    [Fact]
    public void Evaluates_pi()
    {
        Assert.True(Calculator.TryEvaluate("2*PI", out var result));
        Assert.Equal(2 * Math.PI, result, 12);
    }

    [Fact]
    public void Leading_equals_and_format()
    {
        Assert.True(Calculator.TryEvaluate("= 1/3", out var result));
        Assert.Equal("0.3333333333", Calculator.Format(result));
    }

    [Theory]
    [InlineData(1234.5, "1234.5")]
    [InlineData(-2.0, "-2")]
    [InlineData(1.0 / 3, "0.3333333333")]
    [InlineData(1000000.0, "1000000")]
    [InlineData(0.1 + 0.2, "0.3")]
    public void Formats_values(double value, string expected) => Assert.Equal(expected, Calculator.Format(value));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1/0")]
    [InlineData("10 % 0")]
    [InlineData("hello")]
    [InlineData("42")]
    [InlineData("-42")]
    [InlineData("(1+2")]
    [InlineData("1+2)")]
    [InlineData("2+3 apples")]
    [InlineData("sqrt(-1)")]
    [InlineData("2+")]
    [InlineData("pi")]
    [InlineData("1.2.3+1")]
    public void Rejects_invalid(string input)
    {
        Assert.False(Calculator.TryEvaluate(input, out _));
    }

    [Fact]
    public void Deep_nesting_fails_gracefully() =>
        Assert.False(Calculator.TryEvaluate(new string('(', 100_000) + "1+1" + new string(')', 100_000), out _));
}

public class UnitConverterTests
{
    [Theory]
    [InlineData("5 km to mi", "3.10686 mi")]
    [InlineData("100 f to c", "37.7778 c")]
    [InlineData("1 gib to mb", "1073.74")]
    [InlineData("5km in miles", "3.10686 miles")]
    [InlineData("3.5 GB to MB", "3500 mb")]
    [InlineData("70 kg to lb", "154.324 lb")]
    [InlineData("0 c to k", "273.15 k")]
    [InlineData("1 hour = min", "60 min")]
    [InlineData("100 km/h to mph", "62.1371 mph")]
    [InlineData("1 gal to l", "3.78541 l")]
    [InlineData("12 in to cm", "30.48 cm")]
    public void Converts(string input, string expectedFragment)
    {
        Assert.True(UnitConverter.TryConvert(input, out var result));
        Assert.Contains(expectedFragment, result);
    }

    [Fact]
    public void Result_includes_source()
    {
        Assert.True(UnitConverter.TryConvert("5 km to mi", out var result));
        Assert.Equal("5 km = 3.10686 mi", result);
    }

    [Theory]
    [InlineData("1 kg to km")]
    [InlineData("banana")]
    [InlineData("")]
    [InlineData("5 km to")]
    [InlineData("5 parsecs to km")]
    [InlineData("km to mi")]
    public void Rejects_invalid(string input)
    {
        Assert.False(UnitConverter.TryConvert(input, out _));
    }
}

public class FuzzyMatcherTests
{
    [Fact]
    public void Matches_subsequence() => Assert.True(FuzzyMatcher.Score("chr", "Google Chrome") > 0);

    [Fact]
    public void No_match_is_zero() => Assert.Equal(0, FuzzyMatcher.Score("xyz", "Chrome"));

    [Fact]
    public void Out_of_order_is_zero() => Assert.Equal(0, FuzzyMatcher.Score("ba", "ab"));

    [Fact]
    public void Empty_query_scores_one() => Assert.Equal(1, FuzzyMatcher.Score("", "anything"));

    [Fact]
    public void Word_starts_beat_scattered() =>
        Assert.True(FuzzyMatcher.Score("gc", "Google Chrome") > FuzzyMatcher.Score("gc", "Magic Mouse"));

    [Fact]
    public void Exact_beats_prefix() =>
        Assert.True(FuzzyMatcher.Score("notepad", "notepad") > FuzzyMatcher.Score("note", "notepad++"));

    [Fact]
    public void Word_start_prefix_beats_mid_word() =>
        Assert.True(FuzzyMatcher.Score("vs", "Visual Studio") > FuzzyMatcher.Score("vs", "Devs tools"));

    [Fact]
    public void Case_insensitive() => Assert.Equal(FuzzyMatcher.Score("CHROME", "chrome"), FuzzyMatcher.Score("chrome", "Chrome"));

    [Fact]
    public void CamelCase_boundaries_count_as_word_starts() =>
        Assert.True(FuzzyMatcher.Score("vc", "VisualCode") > FuzzyMatcher.Score("vc", "Avocado"));

    [Fact]
    public void Shorter_candidate_wins_on_tie() =>
        Assert.True(FuzzyMatcher.Score("term", "Terminal") > FuzzyMatcher.Score("term", "Terminal Preview Edition"));
}

public class EmojiCatalogTests
{
    [Fact]
    public void Catalog_is_large_and_unique()
    {
        Assert.True(EmojiCatalog.All.Count >= 200);
        Assert.Equal(EmojiCatalog.All.Count, EmojiCatalog.All.Select(e => e.Emoji).Distinct().Count());
    }

    [Fact]
    public void Search_heart_returns_heart_first()
    {
        var first = EmojiCatalog.Search("heart").First();
        Assert.Contains("heart", first.Name, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Search_thumbs_finds_thumbs_up() =>
        Assert.Contains(EmojiCatalog.Search("thumbs"), e => e.Emoji == "👍");

    [Fact]
    public void Empty_search_returns_max() => Assert.Equal(20, EmojiCatalog.Search("").Count());

    [Fact]
    public void Search_respects_max() => Assert.True(EmojiCatalog.Search("face", 5).Count() <= 5);

    [Fact]
    public void Search_no_match_is_empty() => Assert.Empty(EmojiCatalog.Search("zzzzqqqq"));
}
