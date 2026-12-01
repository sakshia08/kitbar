// SPDX-License-Identifier: GPL-3.0-or-later
namespace Kitbar.Core.Clipboard;

public enum ClipKind { Text, Image, Files }

/// <param name="Text">The text, the file list (newline separated), or the image file path.</param>
public sealed record ClipEntry(string Id, ClipKind Kind, string Text, DateTime At, bool Pinned);

public sealed class ClipboardHistoryModel(int max)
{
    private readonly List<ClipEntry> _items = new();
    private readonly object _gate = new();

    public int Max { get; set; } = max;
    public event Action? Changed;

    /// <summary>Pinned first, then newest first.</summary>
    public IReadOnlyList<ClipEntry> Items
    {
        get { lock (_gate) return _items.OrderByDescending(i => i.Pinned).ThenByDescending(i => i.At).ToList(); }
    }

    public void Add(ClipKind kind, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        lock (_gate)
        {
            var existing = _items.FindIndex(i => i.Kind == kind && i.Text == text);
            bool pinned = false;
            if (existing >= 0) { pinned = _items[existing].Pinned; _items.RemoveAt(existing); }
            var last = _items.Count == 0 ? DateTime.MinValue : _items.Max(i => i.At);
            var at = DateTime.Now > last ? DateTime.Now : last.AddTicks(1); // strictly increasing
            _items.Add(new ClipEntry(Guid.NewGuid().ToString("N"), kind, text, at, pinned));
            Trim();
        }
        Changed?.Invoke();
    }

    public void TogglePin(string id) => Update(id, e => e with { Pinned = !e.Pinned });

    public void Remove(string id)
    {
        lock (_gate) _items.RemoveAll(i => i.Id == id);
        Changed?.Invoke();
    }

    public void ClearUnpinned()
    {
        lock (_gate) _items.RemoveAll(i => !i.Pinned);
        Changed?.Invoke();
    }

    public IEnumerable<ClipEntry> Search(string query) =>
        string.IsNullOrWhiteSpace(query)
            ? Items
            : Items.Where(i => i.Text.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase));

    public void Restore(IEnumerable<ClipEntry> entries)
    {
        lock (_gate) { _items.Clear(); _items.AddRange(entries); Trim(); }
        Changed?.Invoke();
    }

    private void Update(string id, Func<ClipEntry, ClipEntry> change)
    {
        lock (_gate)
        {
            var i = _items.FindIndex(e => e.Id == id);
            if (i < 0) return;
            _items[i] = change(_items[i]);
        }
        Changed?.Invoke();
    }

    private void Trim()
    {
        var unpinned = _items.Where(i => !i.Pinned).OrderByDescending(i => i.At).ToList();
        foreach (var old in unpinned.Skip(Math.Max(0, Max)))
            _items.Remove(old);
    }
}
