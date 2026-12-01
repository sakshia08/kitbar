// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;
using WpfClipboard = System.Windows.Clipboard;

namespace Kitbar.App.Features.Clipboard;

public sealed class PastePlainSettings
{
    public string Shortcut { get; set; } = "Ctrl+Alt+Shift+V";
    public bool RestoreOriginal { get; set; } = true;
}

/// <summary>Pastes the clipboard's text without formatting, then puts the original clipboard back.</summary>
public sealed class PastePlainModule(FeatureContext ctx) : FeatureModule<PastePlainSettings>(ctx, "pastePlain")
{
    private bool _busy;

    protected override void OnStart() => Hotkey(Settings.Shortcut, () => _ = PasteAsync());

    private async Task PasteAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var text = ClipboardMonitor.Retry(() => WpfClipboard.ContainsText() ? WpfClipboard.GetText() : null);
            if (string.IsNullOrEmpty(text)) { Osd.Show("Nothing to paste as text"); return; }
            var snapshot = Settings.RestoreOriginal ? ClipboardSnapshot.Take() : null;
            if (!ClipboardMonitor.Retry(() => WpfClipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), copy: true))) return;
            await InputSender.WaitForModifiersReleasedAsync();
            InputSender.Chord(InputSender.VK_CONTROL, 0x56 /* V */);
            if (snapshot is not null)
            {
                await Task.Delay(400); // let the target app read the clipboard first
                snapshot.Restore();
            }
        }
        catch (Exception ex) { Log.Error("Paste as plain text failed", ex); }
        finally { _busy = false; }
    }

    public override FrameworkElement CreateSettings()
    {
        var hk = new HotkeyBox(Settings.Shortcut);
        hk.HotkeyChanged += s => { Settings.Shortcut = s; SaveAndRestart(); };
        return Ui.Card(Ui.Stack(
            Ui.Row("Shortcut", hk),
            Ui.Toggle("Put the original formatted content back afterwards", Settings.RestoreOriginal, v => { Settings.RestoreOriginal = v; SaveSettings(); })));
    }

    public override FrameworkElement CreateTile() => Ui.Muted($"Press {Settings.Shortcut} to paste without formatting.");
}
