// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Specialized;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Kitbar.Core.Clipboard;
using WpfClipboard = System.Windows.Clipboard;

namespace Kitbar.App.Features.Clipboard;

public sealed class ClipboardHistorySettings
{
    public string Shortcut { get; set; } = "Ctrl+Alt+V";
    public int MaxItems { get; set; } = 200;
    public bool KeepAfterRestart { get; set; } = true;
    public bool CaptureImages { get; set; } = true;
    public bool PasteOnSelect { get; set; } = true;
}

public sealed class ClipboardHistoryModule(FeatureContext ctx) : FeatureModule<ClipboardHistorySettings>(ctx, "clipboardHistory"), ICommandProvider
{
    private ClipboardHistoryModel _model = new(200);
    private ClipboardHistoryWindow? _window;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    private string StorePath => Path.Combine(Ctx.DataDir, "clipboard.json");
    private string ImageDir => Path.Combine(Ctx.DataDir, "clips");

    internal ClipboardHistoryModel Model => _model;

    protected override void OnStart()
    {
        _model = new ClipboardHistoryModel(Settings.MaxItems);
        if (Settings.KeepAfterRestart) Load();
        _model.Changed += OnModelChanged;
        _saveTimer.Tick += OnSaveTick;
        Ctx.Clipboard.Changed += Capture;
        Track(() => Ctx.Clipboard.Changed -= Capture);
        Hotkey(Settings.Shortcut, ShowPicker);
    }

    protected override void OnStop()
    {
        _model.Changed -= OnModelChanged;
        _saveTimer.Tick -= OnSaveTick;
        _saveTimer.Stop();
        Persist();
        _window?.Close();
        _window = null;
    }

    private void OnModelChanged() { _saveTimer.Stop(); _saveTimer.Start(); NotifyUpdated(); }
    private void OnSaveTick(object? s, EventArgs e) { _saveTimer.Stop(); Persist(); }

    private void Capture()
    {
        if (Ctx.Clipboard.IsSensitive()) return;
        try
        {
            if (ClipboardMonitor.Retry(() => WpfClipboard.ContainsFileDropList()))
            {
                var files = ClipboardMonitor.Retry(() => WpfClipboard.GetFileDropList());
                if (files is { Count: > 0 }) _model.Add(ClipKind.Files, string.Join("\n", files.Cast<string>()));
            }
            else if (ClipboardMonitor.Retry(() => WpfClipboard.ContainsText()))
            {
                var text = ClipboardMonitor.Retry(() => WpfClipboard.GetText());
                if (!string.IsNullOrEmpty(text) && text.Length <= 1_000_000) _model.Add(ClipKind.Text, text);
            }
            else if (Settings.CaptureImages && ClipboardMonitor.Retry(() => WpfClipboard.ContainsImage()))
            {
                var image = ClipboardMonitor.Retry(() => WpfClipboard.GetImage());
                if (image is not null && SaveImage(image) is { } path) _model.Add(ClipKind.Image, path);
            }
        }
        catch (Exception ex) { Log.Error("Clipboard capture failed", ex); }
    }

    private string? SaveImage(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        if (ms.Length > 25_000_000) return null;
        var bytes = ms.ToArray();
        Directory.CreateDirectory(ImageDir);
        var path = Path.Combine(ImageDir, Convert.ToHexString(SHA1.HashData(bytes))[..16] + ".png");
        if (!File.Exists(path)) File.WriteAllBytes(path, bytes);
        return path;
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(StorePath)) return;
            var items = JsonSerializer.Deserialize<List<ClipEntry>>(File.ReadAllText(StorePath)) ?? [];
            _model.Restore(items.Where(i => i.Kind != ClipKind.Image || File.Exists(i.Text)));
        }
        catch (Exception ex) { Log.Error("Could not load clipboard history", ex); }
    }

    private void Persist()
    {
        try
        {
            var items = Settings.KeepAfterRestart ? _model.Items : [];
            File.WriteAllText(StorePath, JsonSerializer.Serialize(items));
            if (Directory.Exists(ImageDir))
            {
                var keep = items.Where(i => i.Kind == ClipKind.Image).Select(i => i.Text).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var f in Directory.GetFiles(ImageDir, "*.png"))
                    if (!keep.Contains(f) && !_model.Items.Any(i => i.Text.Equals(f, StringComparison.OrdinalIgnoreCase)))
                        File.Delete(f);
            }
        }
        catch (Exception ex) { Log.Error("Could not save clipboard history", ex); }
    }

    private void ShowPicker()
    {
        var previous = Native.GetForegroundWindow();
        _window ??= new ClipboardHistoryWindow(this);
        _window.Open(previous);
    }

    /// <summary>Puts an entry on the clipboard and (optionally) pastes it into the window that was active.</summary>
    internal async Task UseAsync(ClipEntry entry, IntPtr target, bool paste)
    {
        bool ok = entry.Kind switch
        {
            ClipKind.Text => ClipboardMonitor.Retry(() => WpfClipboard.SetText(entry.Text)),
            ClipKind.Files => ClipboardMonitor.Retry(() =>
            {
                var list = new StringCollection();
                list.AddRange(entry.Text.Split('\n'));
                WpfClipboard.SetFileDropList(list);
            }),
            ClipKind.Image => File.Exists(entry.Text) && ClipboardMonitor.Retry(() =>
                WpfClipboard.SetImage(new BitmapImage(new Uri(entry.Text)))),
            _ => false,
        };
        if (!ok) { Osd.Show("Couldn't use that item"); return; }
        _model.Add(entry.Kind, entry.Text); // move to top
        if (!paste || !Settings.PasteOnSelect) { Osd.Show("Copied"); return; }
        if (target != IntPtr.Zero) Native.SetForegroundWindow(target);
        await Task.Delay(60);
        await InputSender.WaitForModifiersReleasedAsync();
        InputSender.Chord(InputSender.VK_CONTROL, 0x56);
    }

    public IEnumerable<CommandItem> Commands() =>
        new[] { new CommandItem("Open clipboard history", Settings.Shortcut, _ => ShowPicker(), Id: "clipboardHistory.open") }.Concat(
        _model.Items.Take(50).Select(e => new CommandItem(
            e.Kind switch { ClipKind.Image => "Image: " + Path.GetFileName(e.Text), ClipKind.Files => "Files: " + string.Join(", ", e.Text.Split('\n').Select(Path.GetFileName)), _ => OneLine(e.Text) },
            "Paste from clipboard history", target => _ = UseAsync(e, target, paste: true), "Clipboard", -5)));

    private static string OneLine(string text)
    {
        var t = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return t.Length > 90 ? t[..90] + "…" : t;
    }

    public override FrameworkElement CreateTile()
    {
        var info = Ui.Muted("");
        return Bind(Ui.Stack(
            info,
            Ui.Spacer(6),
            Ui.Wrap(Ui.Button("Open history", ShowPicker, accent: true), Ui.Button("Clear unpinned", () => _model.ClearUnpinned()))),
            () => info.Text = $"{_model.Items.Count} item(s) · {Settings.Shortcut} opens the picker");
    }

    public override FrameworkElement CreateSettings()
    {
        var hk = new HotkeyBox(Settings.Shortcut);
        hk.HotkeyChanged += s => { Settings.Shortcut = s; SaveAndRestart(); };
        var max = Ui.Combo([50, 100, 200, 500, 1000], Settings.MaxItems, n => $"{n} items", n => { Settings.MaxItems = n; _model.Max = n; SaveSettings(); });
        return Ui.Card(Ui.Stack(
            Ui.Row("Open the picker", hk),
            Ui.Row("Keep up to", max, "Pinned items are never removed"),
            Ui.Toggle("Paste the item right away (otherwise just copy it)", Settings.PasteOnSelect, v => { Settings.PasteOnSelect = v; SaveSettings(); }),
            Ui.Toggle("Remember history after restarting", Settings.KeepAfterRestart, v => { Settings.KeepAfterRestart = v; SaveSettings(); Persist(); }),
            Ui.Toggle("Save copied images", Settings.CaptureImages, v => { Settings.CaptureImages = v; SaveSettings(); }),
            Ui.Muted("Stored only on this PC. Items that password managers mark as private are never saved."),
            Ui.Spacer(),
            Ui.Button("Clear everything", () => { _model.Restore([]); Persist(); })));
    }
}
