// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Windows;
using System.Windows.Media.Imaging;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Microsoft.Win32;
using WpfClipboard = System.Windows.Clipboard;

namespace Kitbar.App.Features.Capture;

public sealed class ScreenshotSettings
{
    public string Shortcut { get; set; } = "Ctrl+Alt+Win+S";
    public string DisplayShortcut { get; set; } = "";
    /// <summary>Editor, Copy, Save, CopyAndSave or Pin.</summary>
    public string AfterCapture { get; set; } = "Editor";
    public string Folder { get; set; } = "";
}

/// <summary>Capture an area, a window or a whole display, then annotate, copy, save or pin it.</summary>
public sealed class ScreenshotModule(FeatureContext ctx) : FeatureModule<ScreenshotSettings>(ctx, "screenshot"), ICommandProvider, ScreenshotActions
{
    private static readonly (string Key, string Label)[] AfterOptions =
        [("Editor", "Open the editor"), ("Copy", "Copy to clipboard"), ("Save", "Save to folder"), ("CopyAndSave", "Copy and save"), ("Pin", "Pin on screen")];

    private string? _lastFile;

    private string Folder => string.IsNullOrWhiteSpace(Settings.Folder)
        ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots")
        : Settings.Folder;

    protected override void OnStart()
    {
        Hotkey(Settings.Shortcut, () => _ = CaptureAreaAsync());
        Hotkey(Settings.DisplayShortcut, CaptureDisplay);
    }

    protected override void OnStop()
    {
        foreach (var w in Application.Current.Windows.OfType<Window>().Where(w => w is ScreenshotEditor or PinWindow).ToList()) w.Close();
    }

    public async Task CaptureAreaAsync()
    {
        try
        {
            var sel = await RegionSelector.SelectAsync(SelectMode.Area, "Drag to capture · click a window · Space: whole display · Esc: cancel");
            if (sel?.Image is { } image) Handle(image);
        }
        catch (Exception ex) { Log.Error("Screenshot failed", ex); Osd.Show("Screenshot failed: " + ex.Message); }
    }

    public void CaptureDisplay()
    {
        Native.GetCursorPos(out var p);
        var info = WindowInfo.Info(Native.MonitorFromPoint(p, Native.MONITOR_DEFAULTTONEAREST));
        var r = info.rcMonitor;
        Handle(ScreenCapture.Capture(r.Left, r.Top, r.Width, r.Height));
    }

    private void Handle(BitmapSource image)
    {
        switch (Settings.AfterCapture)
        {
            case "Copy": Copy(image); break;
            case "Save": Save(image, ask: false); break;
            case "CopyAndSave": Copy(image); Save(image, ask: false); break;
            case "Pin": Pin(image); break;
            default: Edit(image); break;
        }
    }

    // ---- ScreenshotActions

    public void Copy(BitmapSource image)
    {
        var data = new DataObject();
        data.SetImage(image);
        data.SetData("PNG", new MemoryStream(ScreenCapture.EncodePng(image))); // keeps transparency for apps that read PNG
        if (ClipboardMonitor.Retry(() => WpfClipboard.SetDataObject(data, copy: true))) Osd.Show("📋 Screenshot copied");
    }

    public bool Save(BitmapSource image, bool ask)
    {
        var name = $"Screenshot {DateTime.Now:yyyy-MM-dd HHmmss}.png";
        string path;
        if (ask)
        {
            Directory.CreateDirectory(Folder);
            var dlg = new SaveFileDialog { FileName = name, InitialDirectory = Folder, Filter = "PNG image|*.png|JPEG image|*.jpg" };
            if (dlg.ShowDialog() != true) return false;
            path = dlg.FileName;
        }
        else
        {
            Directory.CreateDirectory(Folder);
            path = Kitbar.App.Features.MediaTools.MediaFiles.Unique(Folder, System.IO.Path.GetFileNameWithoutExtension(name), ".png");
        }
        try
        {
            BitmapEncoder encoder = path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ? new JpegBitmapEncoder { QualityLevel = 92 } : new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var fs = File.Create(path)) encoder.Save(fs);
            _lastFile = path;
            Osd.Show("💾 Saved to " + System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(path)));
            NotifyUpdated();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Saving screenshot failed", ex);
            Osd.Show("Couldn't save: " + ex.Message);
            return false;
        }
    }

    public void Pin(BitmapSource image)
    {
        Native.GetCursorPos(out _);
        new PinWindow(image, this).Show();
    }

    public void Edit(BitmapSource image)
    {
        var editor = new ScreenshotEditor(image, this);
        editor.Show();
        editor.Activate();
    }

    // ---- UI

    public IEnumerable<CommandItem> Commands() =>
    [
        new("Take screenshot", Settings.Shortcut, t => _ = CaptureAreaAsync(), Id: "screenshot.area"),
        new("Screenshot of the whole display", "Screenshot", _ => CaptureDisplay(), Id: "screenshot.display"),
    ];

    public override FrameworkElement CreateTile()
    {
        var last = Ui.Muted("");
        var open = Ui.Button("Show last", () => { if (_lastFile is not null && File.Exists(_lastFile)) Process.Start("explorer.exe", $"/select,\"{_lastFile}\""); });
        return Bind(Ui.Stack(
            Ui.Wrap(Ui.Button("Capture area", () => _ = CaptureAreaAsync(), accent: true), Ui.Button("Whole display", CaptureDisplay), open),
            Ui.Muted($"{Settings.Shortcut} from anywhere. Click a window to capture just that window."),
            last), () =>
        {
            open.Visibility = _lastFile is null ? Visibility.Collapsed : Visibility.Visible;
            last.Text = _lastFile is null ? "" : "Last: " + System.IO.Path.GetFileName(_lastFile);
        });
    }

    public override FrameworkElement CreateSettings()
    {
        var hk = new HotkeyBox(Settings.Shortcut);
        hk.HotkeyChanged += s => { Settings.Shortcut = s; SaveAndRestart(); };
        var hkDisplay = new HotkeyBox(Settings.DisplayShortcut);
        hkDisplay.HotkeyChanged += s => { Settings.DisplayShortcut = s; SaveAndRestart(); };
        var folder = Ui.Label(Folder);
        return Ui.Card(Ui.Stack(
            Ui.Row("Capture an area or window", hk),
            Ui.Row("Capture the whole display", hkDisplay, "Optional"),
            Ui.Row("After capturing", Ui.Combo(AfterOptions.Select(o => o.Key), Settings.AfterCapture, k => AfterOptions.First(o => o.Key == k).Label,
                k => { Settings.AfterCapture = k; SaveSettings(); })),
            Ui.Row("Save to", Ui.Horizontal(folder, new System.Windows.Controls.Border { Width = 8 }, Ui.Button("Change…", () =>
            {
                var dlg = new OpenFolderDialog { InitialDirectory = Folder };
                if (dlg.ShowDialog() == true) { Settings.Folder = dlg.FolderName; SaveSettings(); folder.Text = Folder; }
            }))),
            Ui.Muted("Editor keys: A arrow · R box · H highlight · P pen · T text · B pixelate · C crop · Ctrl+Z undo · Ctrl+C copy · Ctrl+S save.")));
    }
}
