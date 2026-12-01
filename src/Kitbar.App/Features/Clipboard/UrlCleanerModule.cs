// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Kitbar.Core.Text;
using WpfClipboard = System.Windows.Clipboard;

namespace Kitbar.App.Features.Clipboard;

public sealed class UrlCleanerSettings
{
    public bool Automatic { get; set; } = true;
    public bool ShowNotice { get; set; } = true;
    public string Shortcut { get; set; } = "";
    public int CleanedCount { get; set; }
}

public sealed class UrlCleanerModule(FeatureContext ctx) : FeatureModule<UrlCleanerSettings>(ctx, "urlCleaner")
{
    protected override void OnStart()
    {
        Ctx.Clipboard.Changed += OnClipboard;
        Track(() => Ctx.Clipboard.Changed -= OnClipboard);
        Hotkey(Settings.Shortcut, () => CleanNow(manual: true));
    }

    private void OnClipboard()
    {
        if (Settings.Automatic) CleanNow(manual: false);
    }

    private void CleanNow(bool manual)
    {
        if (Ctx.Clipboard.IsSensitive()) return;
        var text = ClipboardMonitor.Retry(() => WpfClipboard.ContainsText() ? WpfClipboard.GetText() : null);
        if (text is null || !UrlCleaner.TryClean(text, out var cleaned))
        {
            if (manual) Osd.Show("No tracking found in the copied link");
            return;
        }
        if (!ClipboardMonitor.Retry(() => WpfClipboard.SetText(cleaned))) return;
        Settings.CleanedCount++;
        SaveSettings();
        if (Settings.ShowNotice || manual) Osd.Show("Link cleaned");
        NotifyUpdated();
    }

    public override FrameworkElement CreateTile()
    {
        var count = Ui.Muted("");
        var auto = Ui.Toggle("Clean links automatically when copied", Settings.Automatic, v => { Settings.Automatic = v; SaveSettings(); });
        return Bind(Ui.Stack(auto, count), () => count.Text = $"{Settings.CleanedCount} link(s) cleaned so far");
    }

    public override FrameworkElement CreateSettings()
    {
        var hk = new HotkeyBox(Settings.Shortcut);
        hk.HotkeyChanged += s => { Settings.Shortcut = s; SaveAndRestart(); };
        return Ui.Card(Ui.Stack(
            Ui.Toggle("Clean links automatically when copied", Settings.Automatic, v => { Settings.Automatic = v; SaveSettings(); }),
            Ui.Toggle("Show a short notice when a link is cleaned", Settings.ShowNotice, v => { Settings.ShowNotice = v; SaveSettings(); }),
            Ui.Row("Clean the copied link now", hk, "Optional shortcut"),
            Ui.Muted("Removes utm_*, fbclid, gclid, msclkid, si and other tracking parameters. Only acts when the copied text is a single web link.")));
    }
}
