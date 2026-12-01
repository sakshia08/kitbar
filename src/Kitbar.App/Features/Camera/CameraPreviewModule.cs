// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Windows.Devices.Enumeration;

namespace Kitbar.App.Features.Camera;

public enum CameraShape { Circle, Rounded, Rectangle }

public enum CameraSize { Small, Medium, Large }

public sealed class CameraPreviewSettings
{
    public string Shortcut { get; set; } = "Ctrl+Alt+Win+V";
    /// <summary>DeviceInformation.Id of the camera; empty for the first one found.</summary>
    public string CameraId { get; set; } = "";
    public bool Mirror { get; set; } = true;
    public CameraShape Shape { get; set; } = CameraShape.Rounded;
    public CameraSize Size { get; set; } = CameraSize.Medium;
    /// <summary>Width set by dragging the corner; 0 uses <see cref="Size"/>.</summary>
    public double Width { get; set; }
    public double? Left { get; set; }
    public double? Top { get; set; }

    public static double PresetWidth(CameraSize size) => size switch
    {
        CameraSize.Small => 200,
        CameraSize.Large => 480,
        _ => 320,
    };
}

/// <summary>A floating, always-on-top mirror of the webcam to check how you look before a call.</summary>
public sealed class CameraPreviewModule(FeatureContext ctx) : FeatureModule<CameraPreviewSettings>(ctx, "cameraPreview"), ICommandProvider
{
    private CameraWindow? _window;

    public bool IsOpen => _window is not null;

    protected override void OnStart()
    {
        Hotkey(Settings.Shortcut, Toggle);
    }

    protected override void OnStop() => Close();

    /// <summary>Shows the preview, or closes it (releasing the camera) if it is open.</summary>
    public void Toggle()
    {
        if (!Ctx.Dispatcher.CheckAccess()) { Ctx.Dispatcher.BeginInvoke(Toggle); return; }
        if (IsOpen) Close(); else Open();
    }

    private void Open()
    {
        if (_window is not null) { _window.Activate(); return; }
        var w = new CameraWindow(Settings, SaveSettings);
        w.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_window, w)) return;
            _window = null;
            NotifyUpdated();
        };
        _window = w;
        w.Show();
        w.Activate();
        NotifyUpdated();
    }

    private void Close()
    {
        var w = _window;
        _window = null;
        w?.Close();
        NotifyUpdated();
    }

    public IEnumerable<CommandItem> Commands()
    {
        yield return new CommandItem(IsOpen ? "Hide camera preview" : "Show camera preview", Settings.Shortcut, _ => Run(Toggle), Id: "cameraPreview.toggle");
    }

    public override FrameworkElement CreateTile()
    {
        var button = Ui.Button("Show camera", () => Run(Toggle), accent: true);
        return Ui.Stack(
            Ui.Wrap(Bind(button, () => button.Content = IsOpen ? "Hide camera" : "Show camera")),
            Ui.Muted(string.IsNullOrEmpty(Settings.Shortcut) ? "Mirror of your webcam." : $"{Settings.Shortcut} shows or hides it."));
    }

    public override FrameworkElement CreateSettings()
    {
        var hk = new HotkeyBox(Settings.Shortcut);
        hk.HotkeyChanged += s => { Settings.Shortcut = s; SaveAndRestart(); };

        return Ui.Card(Ui.Stack(
            Ui.Row("Show / hide shortcut", hk),
            Ui.Row("Camera", CameraCombo()),
            Ui.Toggle("Mirror (like a mirror, not like others see you)", Settings.Mirror, v => { Settings.Mirror = v; Changed(); }),
            Ui.Row("Shape", Ui.Combo(Enum.GetValues<CameraShape>(), Settings.Shape, s => s.ToString(), s => { Settings.Shape = s; Changed(); })),
            Ui.Row("Size", Ui.Combo(Enum.GetValues<CameraSize>(), Settings.Size, s => s.ToString(),
                s => { Settings.Size = s; Settings.Width = 0; Changed(); }), "Drag the window's corner for any size in between."),
            Ui.Muted("Drag the preview to move it, right-click it for options, Esc closes it. " +
                     "It shares the camera, so it also works while Teams or Zoom use it (if the camera driver allows).")));
    }

    private void Changed()
    {
        SaveSettings();
        _window?.ApplySettings();
    }

    private ComboBox CameraCombo()
    {
        var combo = new ComboBox { MinWidth = 200 };
        combo.Items.Add(new ComboBoxItem { Content = "Default camera", Tag = "" });
        combo.SelectedIndex = 0;
        var loaded = false;
        combo.Loaded += async (_, _) =>
        {
            if (loaded) return;
            loaded = true;
            try
            {
                var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
                foreach (var d in devices)
                {
                    combo.Items.Add(new ComboBoxItem { Content = d.Name, Tag = d.Id });
                    if (d.Id == Settings.CameraId) combo.SelectedIndex = combo.Items.Count - 1;
                }
                if (devices.Count == 0) combo.Items.Add(new ComboBoxItem { Content = "No camera found", IsEnabled = false });
            }
            catch (Exception ex) { Log.Error("Could not list cameras", ex); }
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is not ComboBoxItem { Tag: string id } || id == Settings.CameraId) return;
                Settings.CameraId = id;
                SaveSettings();
                _window?.RestartCamera();
            };
        };
        return combo;
    }
}
