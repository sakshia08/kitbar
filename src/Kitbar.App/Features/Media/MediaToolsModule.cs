// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;

namespace Kitbar.App.Features.MediaTools;

public sealed class MediaToolsSettings
{
    /// <summary>Small / Balanced / High (CRF 30 / 26 / 22).</summary>
    public string CompressQuality { get; set; } = "Balanced";
    /// <summary>0 keeps the original height.</summary>
    public int CompressMaxHeight { get; set; }
    public int GifFps { get; set; } = 12;
    /// <summary>0 keeps the original width.</summary>
    public int GifWidth { get; set; } = 480;
    /// <summary>PNG / JPEG / WebP.</summary>
    public string ImageFormat { get; set; } = "JPEG";
    public int Quality { get; set; } = 85;
    public int MaxWidth { get; set; }
    public int MaxHeight { get; set; }
    public string Watermark { get; set; } = "";
    public int LastTab { get; set; }
}

/// <summary>A window for quick media chores: compress videos, make GIFs, convert images, extract text.</summary>
public sealed class MediaToolsModule(FeatureContext ctx) : FeatureModule<MediaToolsSettings>(ctx, "mediaTools"), ICommandProvider
{
    private MediaToolsWindow? _window;

    protected override void OnStart() { }

    protected override void OnStop()
    {
        _window?.Close();
        _window = null;
    }

    private void Open(int? tab = null)
    {
        if (_window is null)
        {
            _window = new MediaToolsWindow(Settings, SaveSettings);
            _window.Closed += (_, _) => _window = null;
            _window.Show();
        }
        if (tab is int t) _window.SelectTab(t);
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    public IEnumerable<CommandItem> Commands()
    {
        yield return new CommandItem("Media tools: compress video, make GIF, convert images", "Also extracts text from images", _ => Run(() => Open()));
        yield return new CommandItem("Extract text from image (OCR)", "Media tools", _ => Run(() => Open(3)));
    }

    public override FrameworkElement CreateTile() => Ui.Stack(
        Ui.Wrap(Ui.Button("Open media tools", () => Run(() => Open()), accent: true)),
        Ui.Muted("Compress videos, make GIFs, convert or watermark images, and copy text out of screenshots."));

    public override FrameworkElement CreateSettings() => Ui.Stack(
        Ui.Card(Ui.Stack(
            Ui.Label("Drop files on the Media tools window, or click its drop area to pick them. Results are saved next to the originals."),
            Ui.Spacer(6),
            Ui.Wrap(Ui.Button("Open media tools", () => Run(() => Open()), accent: true)))),
        Ui.Card(FfmpegUi.Status(), "FFmpeg (for video and WebP)"));
}
