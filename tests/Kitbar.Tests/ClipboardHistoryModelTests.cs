// SPDX-License-Identifier: GPL-3.0-or-later
using Kitbar.Core.Clipboard;

namespace Kitbar.Tests;

public class ClipboardHistoryModelTests
{
    [Fact]
    public void Newest_first()
    {
        var m = new ClipboardHistoryModel(10);
        m.Add(ClipKind.Text, "a");
        m.Add(ClipKind.Text, "b");
        Assert.Equal(new[] { "b", "a" }, m.Items.Select(i => i.Text));
    }

    [Fact]
    public void Duplicate_moves_to_top()
    {
        var m = new ClipboardHistoryModel(10);
        m.Add(ClipKind.Text, "a");
        m.Add(ClipKind.Text, "b");
        m.Add(ClipKind.Text, "a");
        Assert.Equal(new[] { "a", "b" }, m.Items.Select(i => i.Text));
    }

    [Fact]
    public void Evicts_oldest_unpinned_but_never_pinned()
    {
        var m = new ClipboardHistoryModel(2);
        m.Add(ClipKind.Text, "keep");
        m.TogglePin(m.Items[0].Id);
        m.Add(ClipKind.Text, "x");
        m.Add(ClipKind.Text, "y");
        m.Add(ClipKind.Text, "z");
        Assert.Contains(m.Items, i => i.Text == "keep" && i.Pinned);
        Assert.Equal(new[] { "keep", "z", "y" }, m.Items.Select(i => i.Text));
    }

    [Fact]
    public void Pinned_items_come_first()
    {
        var m = new ClipboardHistoryModel(10);
        m.Add(ClipKind.Text, "old");
        m.Add(ClipKind.Text, "new");
        m.TogglePin(m.Items.Single(i => i.Text == "old").Id);
        Assert.Equal("old", m.Items[0].Text);
    }

    [Fact]
    public void Search_is_case_insensitive()
    {
        var m = new ClipboardHistoryModel(10);
        m.Add(ClipKind.Text, "Hello World");
        m.Add(ClipKind.Text, "other");
        Assert.Single(m.Search("hello"));
        Assert.Equal(2, m.Search("").Count());
    }

    [Fact]
    public void Clear_unpinned_and_remove()
    {
        var m = new ClipboardHistoryModel(10);
        m.Add(ClipKind.Text, "a");
        m.Add(ClipKind.Text, "b");
        m.TogglePin(m.Items.Single(i => i.Text == "a").Id);
        m.ClearUnpinned();
        Assert.Equal(new[] { "a" }, m.Items.Select(i => i.Text));
        m.Remove(m.Items[0].Id);
        Assert.Empty(m.Items);
    }

    [Fact]
    public void Blank_text_is_ignored()
    {
        var m = new ClipboardHistoryModel(10);
        m.Add(ClipKind.Text, "   ");
        Assert.Empty(m.Items);
    }

    [Fact]
    public void Restore_loads_saved_entries()
    {
        var a = new ClipboardHistoryModel(10);
        a.Add(ClipKind.Text, "x");
        var b = new ClipboardHistoryModel(10);
        b.Restore(a.Items);
        Assert.Equal("x", b.Items.Single().Text);
    }
}
