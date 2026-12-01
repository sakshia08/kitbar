// SPDX-License-Identifier: GPL-3.0-or-later
using Kitbar.Core.Text;

namespace Kitbar.Tests;

public class SnippetEngineTests
{
    private static SnippetEngine Engine(params Snippet[] snippets)
    {
        var e = new SnippetEngine(() => "CLIP", () => new DateTime(2026, 12, 1, 9, 5, 0));
        e.SetSnippets(snippets);
        return e;
    }

    private static SnippetMatch? Type(SnippetEngine e, string text)
    {
        SnippetMatch? last = null;
        foreach (var c in text) last = e.OnChar(c);
        return last;
    }

    [Fact]
    public void Expands_trigger_and_reports_backspaces()
    {
        var m = Type(Engine(new Snippet(";sig", "Best, Aman")), ";sig");
        Assert.NotNull(m);
        Assert.Equal(4, m!.Backspaces);
        Assert.Equal("Best, Aman", m.Text);
    }

    [Fact]
    public void Matches_as_suffix_of_typed_text()
    {
        Assert.NotNull(Type(Engine(new Snippet(";sig", "S")), "hello ;sig"));
    }

    [Fact]
    public void Backspace_edits_the_buffer()
    {
        var e = Engine(new Snippet(";sig", "S"));
        Type(e, ";sx");
        e.OnBackspace();
        Assert.Null(e.OnChar('i'));
        Assert.NotNull(e.OnChar('g'));
    }

    [Fact]
    public void Reset_clears_partial_input()
    {
        var e = Engine(new Snippet(";sig", "S"));
        Type(e, ";si");
        e.Reset();
        Assert.Null(e.OnChar('g'));
    }

    [Fact]
    public void Longest_trigger_wins()
    {
        var m = Type(Engine(new Snippet("ig", "short"), new Snippet(";sig", "long")), ";sig");
        Assert.Equal("long", m!.Text);
    }

    [Fact]
    public void Expands_variables()
    {
        var m = Type(Engine(new Snippet(";d", "{date} {time} {clipboard}")), ";d");
        Assert.Equal("2026-12-01 09:05 CLIP", m!.Text);
    }

    [Fact]
    public void No_match_after_expansion_until_typed_again()
    {
        var e = Engine(new Snippet(";a", "x"));
        Assert.NotNull(Type(e, ";a"));
        Assert.Null(e.OnChar('b'));
    }

    [Fact]
    public void Empty_triggers_are_ignored()
    {
        Assert.Null(Type(Engine(new Snippet("", "x")), "abc"));
    }
}
