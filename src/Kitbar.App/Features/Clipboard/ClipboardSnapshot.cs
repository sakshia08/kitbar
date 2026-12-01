// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using Kitbar.App.Services;
using WpfClipboard = System.Windows.Clipboard;

namespace Kitbar.App.Features.Clipboard;

/// <summary>Copies the common clipboard formats so they can be put back after a temporary paste.</summary>
public sealed class ClipboardSnapshot
{
    private static readonly string[] Formats =
    [
        DataFormats.UnicodeText, DataFormats.Text, DataFormats.Rtf, DataFormats.Html, DataFormats.FileDrop, DataFormats.Bitmap,
        "PNG",
    ];

    private readonly DataObject _data = new();
    private bool _empty = true;

    public static ClipboardSnapshot Take()
    {
        var snap = new ClipboardSnapshot();
        var source = ClipboardMonitor.Retry(() => WpfClipboard.GetDataObject());
        if (source is null) return snap;
        foreach (var f in Formats)
        {
            try
            {
                if (!source.GetDataPresent(f, false)) continue;
                var value = source.GetData(f, false);
                if (value is null) continue;
                snap._data.SetData(f, value);
                snap._empty = false;
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or OutOfMemoryException) { }
        }
        return snap;
    }

    public void Restore()
    {
        if (_empty) return;
        ClipboardMonitor.Retry(() => WpfClipboard.SetDataObject(_data, copy: true));
    }
}
