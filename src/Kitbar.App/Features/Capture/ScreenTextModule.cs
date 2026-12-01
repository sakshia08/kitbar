// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Windows;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;
using WpfClipboard = System.Windows.Clipboard;

namespace Kitbar.App.Features.Capture;

public sealed class ScreenTextSettings
{
    public string Shortcut { get; set; } = "Ctrl+Alt+Win+T";
    public bool KeepLineBreaks { get; set; } = true;
    public bool ReadQrCodes { get; set; } = true;
    public bool OpenQrLinks { get; set; }
}

/// <summary>Select any part of the screen and its text (or QR code) is copied. Works offline.</summary>
public sealed class ScreenTextModule(FeatureContext ctx) : FeatureModule<ScreenTextSettings>(ctx, "screenOCR"), ICommandProvider
{
    private string _last = "";

    protected override void OnStart() => Hotkey(Settings.Shortcut, () => _ = CaptureAsync());

    public async Task CaptureAsync()
    {
        try
        {
            var sel = await RegionSelector.SelectAsync(SelectMode.Area, "Select the text or QR code to copy · Esc: cancel");
            if (sel?.Image is not { } image) return;

            if (Settings.ReadQrCodes && await Task.Run(() => TextRecognizer.DecodeBarcode(image)) is { Length: > 0 } code)
            {
                Copy(code);
                bool isLink = Uri.TryCreate(code, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
                if (isLink && Settings.OpenQrLinks) Process.Start(new ProcessStartInfo(code) { UseShellExecute = true });
                Osd.Show(isLink ? "🔗 QR link copied" : "📋 Code copied", 2);
                return;
            }

            var outcome = await TextRecognizer.RecognizeAsync(image, Settings.KeepLineBreaks);
            if (outcome.Text is null) { Osd.Show(outcome.Problem ?? "No text found", 2.5); return; }
            Copy(outcome.Text);
            int words = outcome.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
            Osd.Show($"📋 Copied {words} word{(words == 1 ? "" : "s")}");
        }
        catch (Exception ex) { Log.Error("Copy text from screen failed", ex); Osd.Show("Couldn't read text: " + ex.Message); }
    }

    private void Copy(string text)
    {
        _last = text;
        ClipboardMonitor.Retry(() => WpfClipboard.SetText(text));
        NotifyUpdated();
    }

    public IEnumerable<CommandItem> Commands() =>
        [new("Copy text from screen", "Also reads QR codes · " + Settings.Shortcut, t => _ = CaptureAsync(), Id: "screenOCR.capture")];

    public override FrameworkElement CreateTile()
    {
        var last = Ui.Muted("");
        return Bind(Ui.Stack(
            Ui.Wrap(Ui.Button("Copy text from screen", () => _ = CaptureAsync(), accent: true)),
            Ui.Muted($"{Settings.Shortcut} · reads QR codes too · works offline"),
            last), () => last.Text = _last.Length == 0 ? "" : "Last: " + (_last.Length > 80 ? _last[..80].ReplaceLineEndings(" ") + "…" : _last.ReplaceLineEndings(" ")));
    }

    public override FrameworkElement CreateSettings()
    {
        var hk = new HotkeyBox(Settings.Shortcut);
        hk.HotkeyChanged += s => { Settings.Shortcut = s; SaveAndRestart(); };
        return Ui.Card(Ui.Stack(
            Ui.Row("Shortcut", hk),
            Ui.Toggle("Keep line breaks", Settings.KeepLineBreaks, v => { Settings.KeepLineBreaks = v; SaveSettings(); }),
            Ui.Toggle("Read QR codes and barcodes", Settings.ReadQrCodes, v => { Settings.ReadQrCodes = v; SaveSettings(); }),
            Ui.Toggle("Open links from QR codes in the browser", Settings.OpenQrLinks, v => { Settings.OpenQrLinks = v; SaveSettings(); }),
            Ui.Muted("Uses the text-recognition languages installed in Windows (Settings → Time & language → Language & region).")));
    }
}
