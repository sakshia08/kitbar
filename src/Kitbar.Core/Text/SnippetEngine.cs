// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;

namespace Kitbar.Core.Text;

public sealed record Snippet(string Trigger, string Expansion);

/// <param name="Backspaces">How many typed characters to erase (the trigger length).</param>
public sealed record SnippetMatch(int Backspaces, string Text);

/// <summary>
/// Watches typed characters and reports when the typed text ends with a trigger.
/// Pure logic: the keyboard hook feeds it and performs the replacement.
/// </summary>
public sealed class SnippetEngine(Func<string> clipboard, Func<DateTime> now)
{
    private readonly StringBuilder _buffer = new();
    private Snippet[] _snippets = [];
    private int _maxLen;

    public void SetSnippets(IEnumerable<Snippet> snippets)
    {
        _snippets = snippets.Where(s => !string.IsNullOrEmpty(s.Trigger))
                            .OrderByDescending(s => s.Trigger.Length).ToArray();
        _maxLen = _snippets.Length == 0 ? 0 : _snippets[0].Trigger.Length;
        Reset();
    }

    public void Reset() => _buffer.Clear();

    public void OnBackspace()
    {
        if (_buffer.Length > 0) _buffer.Length--;
    }

    public SnippetMatch? OnChar(char c)
    {
        if (_maxLen == 0) return null;
        _buffer.Append(c);
        if (_buffer.Length > _maxLen) _buffer.Remove(0, _buffer.Length - _maxLen);

        var typed = _buffer.ToString();
        foreach (var s in _snippets)
        {
            if (typed.EndsWith(s.Trigger, StringComparison.Ordinal))
            {
                Reset();
                return new SnippetMatch(s.Trigger.Length, Expand(s.Expansion));
            }
        }
        return null;
    }

    private string Expand(string text)
    {
        if (!text.Contains('{')) return text;
        var t = now();
        return text.Replace("{date}", t.ToString("yyyy-MM-dd"))
                   .Replace("{time}", t.ToString("HH:mm"))
                   .Replace("{clipboard}", text.Contains("{clipboard}") ? clipboard() : "");
    }
}
