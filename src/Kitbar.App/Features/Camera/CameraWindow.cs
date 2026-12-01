// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kitbar.App.Services;
using Windows.Devices.Enumeration;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;
using Size = System.Windows.Size;

namespace Kitbar.App.Features.Camera;

/// <summary>
/// Borderless, always-on-top webcam mirror. Owns the camera: it starts when the window becomes
/// visible and is fully released (reader + MediaCapture disposed) when it hides or closes.
/// </summary>
public sealed class CameraWindow : Window
{
    private const double MinWidthPx = 120, MaxWidthPx = 1600;
    private static readonly Guid ByteAccessIid = new("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D"); // IMemoryBufferByteAccess

    private readonly CameraPreviewSettings _settings;
    private readonly Action _save;
    private readonly Border _video;
    private readonly Image _image;
    private readonly ScaleTransform _mirror = new(1, 1);
    private readonly Border _messageBox;
    private readonly TextBlock _message;
    private readonly Button _privacyButton;
    private readonly Action _present;

    private MediaCapture? _capture;
    private MediaFrameReader? _reader;
    private int _generation;
    private bool _closed;
    private double _videoAspect = 16.0 / 9;
    private IReadOnlyList<DeviceInformation> _cameras = [];

    // Frame hand-off: the capture thread fills _pixels only while _busy is 0 → 1 (it owns it),
    // the UI thread draws it and sets _busy back to 0. Frames that arrive meanwhile are dropped.
    private int _busy;
    private byte[] _pixels = [];
    private int _frameWidth, _frameHeight;
    private WriteableBitmap? _bitmap;
    private bool _gotFrame;

    public CameraWindow(CameraPreviewSettings settings, Action save)
    {
        _settings = settings;
        _save = save;
        _present = Present;

        Title = "Camera preview";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;

        _image = new Image
        {
            Stretch = Stretch.UniformToFill, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = _mirror,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.Linear);

        _message = new TextBlock
        {
            Foreground = Brushes.White, FontSize = 13, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
        };
        _privacyButton = new Button
        {
            Content = "Open camera privacy settings", Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(10, 4, 10, 5),
            HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed,
        };
        _privacyButton.Click += (_, _) => OpenPrivacySettings();
        var messageStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        messageStack.Children.Add(_message);
        messageStack.Children.Add(_privacyButton);
        _messageBox = new Border { Padding = new Thickness(18), Child = messageStack, Visibility = Visibility.Collapsed };

        var layers = new Grid { ClipToBounds = true };
        layers.Children.Add(_image);
        layers.Children.Add(_messageBox);
        _video = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x1F, 0x1F, 0x24)), Child = layers, Cursor = Cursors.SizeAll,
            ContextMenu = new ContextMenu(),
        };
        _video.MouseLeftButtonDown += OnDragMove;
        _video.ContextMenuOpening += (_, _) => BuildMenu(_video.ContextMenu!);
        _video.SizeChanged += (_, _) => UpdateClip();

        var grip = new Thumb
        {
            Width = 18, Height = 18, Cursor = Cursors.SizeNWSE, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom, Template = GripTemplate(),
        };
        grip.DragDelta += OnResize;
        grip.DragCompleted += (_, _) => Remember();

        var root = new Grid();
        root.Children.Add(_video);
        root.Children.Add(grip);
        Content = root;

        ApplySettings();
        PlaceOnScreen();

        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        IsVisibleChanged += (_, _) => { if (IsVisible) _ = StartCameraAsync(); else StopCamera(); };
        Closed += (_, _) => { _closed = true; StopCamera(); };
    }

    public bool IsShowingVideo => _reader is not null;

    /// <summary>Re-reads mirror, shape and size from the settings.</summary>
    public void ApplySettings()
    {
        _mirror.ScaleX = _settings.Mirror ? -1 : 1;
        UpdateSize();
        UpdateClip();
    }

    /// <summary>Reopens the camera (after the chosen camera changed).</summary>
    public void RestartCamera()
    {
        if (IsVisible && !_closed) _ = StartCameraAsync();
    }

    // ---------- Layout ----------

    private double Aspect => _settings.Shape == CameraShape.Circle ? 1 : _videoAspect;

    private void UpdateSize()
    {
        var w = Math.Clamp(_settings.Width > 0 ? _settings.Width : CameraPreviewSettings.PresetWidth(_settings.Size), MinWidthPx, MaxWidthPx);
        Width = w;
        Height = Math.Round(w / Aspect);
    }

    private void UpdateClip()
    {
        double w = _video.ActualWidth, h = _video.ActualHeight;
        if (w <= 0 || h <= 0) return;
        _video.Clip = _settings.Shape switch
        {
            CameraShape.Circle => new EllipseGeometry(new Rect(0, 0, w, h)),
            CameraShape.Rounded => new RectangleGeometry(new Rect(0, 0, w, h), Math.Min(18, w / 6), Math.Min(18, h / 6)),
            _ => null,
        };
        _messageBox.Padding = _settings.Shape == CameraShape.Circle ? new Thickness(w * 0.15) : new Thickness(14);
    }

    private void PlaceOnScreen()
    {
        double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
        double vr = vl + SystemParameters.VirtualScreenWidth, vb = vt + SystemParameters.VirtualScreenHeight;
        if (_settings.Left is double l && _settings.Top is double t &&
            l + Width > vl + 40 && l < vr - 40 && t >= vt - 10 && t < vb - 40)
        {
            Left = l;
            Top = t;
            return;
        }
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - Width - 24;
        Top = wa.Bottom - Height - 24;
    }

    private void OnDragMove(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        try { DragMove(); }
        catch (InvalidOperationException) { return; }
        Remember();
    }

    private void OnResize(object sender, DragDeltaEventArgs e)
    {
        var grow = Math.Abs(e.HorizontalChange) >= Math.Abs(e.VerticalChange * Aspect) ? e.HorizontalChange : e.VerticalChange * Aspect;
        _settings.Width = Math.Round(Math.Clamp(Width + grow, MinWidthPx, MaxWidthPx));
        UpdateSize();
    }

    private void Remember()
    {
        _settings.Left = Left;
        _settings.Top = Top;
        _save();
    }

    private static ControlTemplate GripTemplate()
    {
        // Nearly transparent background so the corner still takes the mouse when the window is a circle.
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x01, 0, 0, 0)));
        var glyph = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
        glyph.SetValue(System.Windows.Shapes.Path.DataProperty, Geometry.Parse("M 14,4 L 4,14 M 14,9 L 9,14"));
        glyph.SetValue(System.Windows.Shapes.Shape.StrokeProperty, new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)));
        glyph.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty, 1.5);
        border.AppendChild(glyph);
        return new ControlTemplate(typeof(Thumb)) { VisualTree = border };
    }

    // ---------- Menu ----------

    private void BuildMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        var mirror = new MenuItem { Header = "Mirror", IsCheckable = true, IsChecked = _settings.Mirror };
        mirror.Click += (_, _) => { _settings.Mirror = mirror.IsChecked; _save(); ApplySettings(); };
        menu.Items.Add(mirror);

        var shape = new MenuItem { Header = "Shape" };
        foreach (var s in Enum.GetValues<CameraShape>())
        {
            var item = new MenuItem { Header = s.ToString(), IsCheckable = true, IsChecked = _settings.Shape == s };
            item.Click += (_, _) => { _settings.Shape = s; _save(); ApplySettings(); };
            shape.Items.Add(item);
        }
        menu.Items.Add(shape);

        var size = new MenuItem { Header = "Size" };
        foreach (var s in Enum.GetValues<CameraSize>())
        {
            var item = new MenuItem { Header = s.ToString(), IsCheckable = true, IsChecked = _settings.Width <= 0 && _settings.Size == s };
            item.Click += (_, _) => { _settings.Size = s; _settings.Width = 0; _save(); ApplySettings(); };
            size.Items.Add(item);
        }
        menu.Items.Add(size);

        if (_cameras.Count > 1)
        {
            var cams = new MenuItem { Header = "Camera" };
            foreach (var d in _cameras)
            {
                var id = d.Id;
                var item = new MenuItem { Header = d.Name, IsCheckable = true, IsChecked = id == _settings.CameraId };
                item.Click += (_, _) => { _settings.CameraId = id; _save(); RestartCamera(); };
                cams.Items.Add(item);
            }
            if (!_cameras.Any(d => d.Id == _settings.CameraId) && cams.Items.Count > 0) ((MenuItem)cams.Items[0]).IsChecked = true;
            menu.Items.Add(cams);
        }

        menu.Items.Add(new Separator());
        var close = new MenuItem { Header = "Close", InputGestureText = "Esc" };
        close.Click += (_, _) => Close();
        menu.Items.Add(close);
    }

    // ---------- Messages ----------

    private void ShowMessage(string? text, bool privacy = false)
    {
        _message.Text = text ?? "";
        _messageBox.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        _privacyButton.Visibility = privacy ? Visibility.Visible : Visibility.Collapsed;
        _image.Visibility = text is null ? Visibility.Visible : Visibility.Hidden;
    }

    private static void OpenPrivacySettings()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:privacy-webcam") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Could not open camera privacy settings", ex); }
    }

    private const string PrivacyText =
        "Camera access is blocked.\nTurn on Settings → Privacy & security → Camera → Let desktop apps access your camera.";
    private const string InUseText = "The camera is being used by another app that doesn't share it.";

    private static string Describe(Exception ex, out bool privacy)
    {
        privacy = false;
        switch ((uint)ex.HResult)
        {
            case 0x80070005: // E_ACCESSDENIED
                privacy = true;
                return PrivacyText;
            case 0xC00DABE0: // MF_E_NO_CAPTURE_DEVICES_AVAILABLE
            case 0x80070490: // ERROR_NOT_FOUND
            case 0xC00D36B3: // MF_E_INVALIDSTREAMNUMBER (device went away)
                return "No camera found.";
            case 0xC00D3704: // MF_E_HW_MFT_FAILED_START_STREAMING
            case 0xC00D3EA3: // MF_E_VIDEO_RECORDING_DEVICE_LOCKED
            case 0xC00DABE4: // MF_E_VIDEO_RECORDING_DEVICE_PREEMPTED
            case 0x800700AA: // ERROR_BUSY
                return InUseText;
            case 0xC00DABE5: // MF_E_VIDEO_RECORDING_DEVICE_INVALIDATED
                return "The camera was disconnected.";
        }
        if (ex is UnauthorizedAccessException) { privacy = true; return PrivacyText; }
        return $"Couldn't start the camera.\n{ex.Message.Trim()}";
    }

    // ---------- Camera ----------

    private async Task StartCameraAsync()
    {
        StopCamera();
        var gen = ++_generation;
        bool Stale() => gen != _generation || _closed || !IsVisible;
        ShowMessage("Starting camera…");
        try
        {
            try { _cameras = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture); }
            catch (Exception ex) { Log.Error("Could not list cameras", ex); }
            if (Stale()) return;

            var (group, source) = await PickSourceAsync(_settings.CameraId);
            if (Stale()) return;
            if (group is null || source is null) { ShowMessage("No camera found."); return; }

            var capture = new MediaCapture();
            try
            {
                await capture.InitializeAsync(new MediaCaptureInitializationSettings
                {
                    SourceGroup = group,
                    SharingMode = MediaCaptureSharingMode.SharedReadOnly,
                    MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                    StreamingCaptureMode = StreamingCaptureMode.Video,
                });
            }
            catch { capture.Dispose(); throw; }
            if (Stale()) { capture.Dispose(); return; }
            _capture = capture;
            capture.Failed += OnCaptureFailed;

            if (!capture.FrameSources.TryGetValue(source.Id, out var frameSource))
            {
                ShowMessage("No camera found.");
                StopCamera();
                return;
            }

            var outputSize = await ChooseOutputSizeAsync(frameSource);
            if (Stale()) return; // StopCamera already released the capture
            var reader = outputSize is { } size
                ? await capture.CreateFrameReaderAsync(frameSource, MediaEncodingSubtypes.Bgra8, size)
                : await capture.CreateFrameReaderAsync(frameSource, MediaEncodingSubtypes.Bgra8);
            if (Stale()) { reader.Dispose(); return; }
            _reader = reader;
            reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
            reader.FrameArrived += OnFrameArrived;
            _gotFrame = false;

            var status = await reader.StartAsync();
            if (Stale()) return;
            switch (status)
            {
                case MediaFrameReaderStartStatus.Success:
                    break;
                case MediaFrameReaderStartStatus.DeviceNotAvailable:
                case MediaFrameReaderStartStatus.ExclusiveControlNotAvailable:
                    StopCamera();
                    ShowMessage(InUseText);
                    break;
                default:
                    StopCamera();
                    ShowMessage($"Couldn't start the camera ({status}).");
                    break;
            }
        }
        catch (Exception ex)
        {
            if (gen != _generation) return;
            StopCamera();
            if (_closed) return;
            var text = Describe(ex, out var privacy);
            Log.Error("Camera preview could not start", ex);
            ShowMessage(text, privacy);
        }
    }

    /// <summary>A source group with a color preview (or record) stream; the chosen camera first.</summary>
    private static async Task<(MediaFrameSourceGroup?, MediaFrameSourceInfo?)> PickSourceAsync(string cameraId)
    {
        var groups = await MediaFrameSourceGroup.FindAllAsync();
        (MediaFrameSourceGroup?, MediaFrameSourceInfo?) first = (null, null);
        foreach (var g in groups)
        {
            var info = g.SourceInfos
                .Where(i => i.SourceKind == MediaFrameSourceKind.Color &&
                            i.MediaStreamType is MediaStreamType.VideoPreview or MediaStreamType.VideoRecord)
                .OrderBy(i => i.MediaStreamType == MediaStreamType.VideoPreview ? 0 : 1)
                .FirstOrDefault();
            if (info is null) continue;
            if (first.Item1 is null) first = (g, info);
            if (!string.IsNullOrEmpty(cameraId) &&
                (g.Id == cameraId || g.SourceInfos.Any(i => i.DeviceInformation?.Id == cameraId)))
                return (g, info);
        }
        return first;
    }

    /// <summary>
    /// Tries to pick a modest native format (640–1280 wide, ≤30 fps). In shared mode the format usually
    /// can't be changed, so anything wider than 1280 is scaled down by the reader instead.
    /// </summary>
    private async Task<BitmapSize?> ChooseOutputSizeAsync(MediaFrameSource source)
    {
        try
        {
            var current = source.CurrentFormat?.VideoFormat;
            if (current is null || current.Width < 640 || current.Width > 1280)
            {
                var best = source.SupportedFormats
                    .Where(f => f.VideoFormat is { Width: >= 640 and <= 1280 } && f.FrameRate is { Denominator: > 0 })
                    .OrderBy(f => Math.Abs((int)f.VideoFormat.Width - 960))
                    .ThenByDescending(f => Math.Min(30.0, (double)f.FrameRate.Numerator / f.FrameRate.Denominator))
                    .FirstOrDefault();
                if (best is not null)
                {
                    try { await source.SetFormatAsync(best); }
                    catch (Exception) { /* shared mode: not allowed to change the format; scale instead */ }
                }
            }
        }
        catch (Exception ex) { Log.Error("Camera format query failed", ex); }

        var fmt = source.CurrentFormat?.VideoFormat;
        if (fmt is null || fmt.Width == 0 || fmt.Height == 0) return null;
        _videoAspect = Math.Clamp((double)fmt.Width / fmt.Height, 0.5, 3);
        UpdateSize();
        if (fmt.Width <= 1280) return null;
        var h = (uint)Math.Round(1280.0 * fmt.Height / fmt.Width) & ~1u;
        return new BitmapSize { Width = 1280, Height = h };
    }

    private void OnCaptureFailed(MediaCapture sender, MediaCaptureFailedEventArgs args)
    {
        Log.Error($"Camera preview failed: 0x{args.Code:X8} {args.Message}");
        Dispatcher.BeginInvoke(() =>
        {
            if (!ReferenceEquals(sender, _capture)) return;
            StopCamera();
            if (_closed) return;
            ShowMessage(args.Code is 0xC00DABE4 or 0xC00D3EA3 ? InUseText : "The camera stopped.\nClose and reopen the preview to try again.");
        });
    }

    /// <summary>Releases the camera so its light goes off. Safe to call repeatedly.</summary>
    private void StopCamera()
    {
        _generation++;
        var reader = _reader;
        var capture = _capture;
        _reader = null;
        _capture = null;
        if (reader is not null)
        {
            reader.FrameArrived -= OnFrameArrived;
            try { reader.Dispose(); } catch (Exception ex) { Log.Error("Camera reader dispose failed", ex); }
        }
        if (capture is not null)
        {
            capture.Failed -= OnCaptureFailed;
            try { capture.Dispose(); } catch (Exception ex) { Log.Error("Camera dispose failed", ex); }
        }
    }

    // ---------- Frames (capture thread) ----------

    private void OnFrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return; // previous frame not drawn yet: drop this one
        var handedOff = false;
        try
        {
            using var frame = sender.TryAcquireLatestFrame();
            using var bitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
            if (bitmap is null) return;
            if (bitmap.BitmapPixelFormat == BitmapPixelFormat.Bgra8)
            {
                if (!CopyPixels(bitmap)) return;
            }
            else
            {
                using var converted = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
                if (!CopyPixels(converted)) return;
            }
            Dispatcher.BeginInvoke(DispatcherPriority.Render, _present);
            handedOff = true;
        }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { Log.Error("Camera frame failed", ex); }
        finally
        {
            if (!handedOff) Volatile.Write(ref _busy, 0);
        }
    }

    /// <summary>Copies plane 0 of a Bgra8 bitmap into <see cref="_pixels"/>, tightly packed.</summary>
    private unsafe bool CopyPixels(SoftwareBitmap bitmap)
    {
        using var buffer = bitmap.LockBuffer(BitmapBufferAccessMode.Read);
        var plane = buffer.GetPlaneDescription(0);
        int w = plane.Width, h = plane.Height, stride = plane.Stride, row = w * 4;
        if (w <= 0 || h <= 0 || stride < row) return false;

        using var reference = buffer.CreateReference();
        var unknown = WinRT.MarshalInterface<IMemoryBufferReference>.FromManaged(reference);
        if (unknown == IntPtr.Zero) return false;
        try
        {
            var iid = ByteAccessIid;
            if (Marshal.QueryInterface(unknown, in iid, out var access) < 0 || access == IntPtr.Zero) return false;
            try
            {
                byte* data;
                uint capacity;
                // IMemoryBufferByteAccess::GetBuffer is vtable slot 3 (after IUnknown's three).
                var getBuffer = (delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, int>)(*(void***)access)[3];
                if (getBuffer(access, &data, &capacity) < 0 || data == null) return false;
                if ((long)plane.StartIndex + (long)stride * (h - 1) + row > capacity) return false;

                var needed = row * h;
                if (_pixels.Length != needed) _pixels = new byte[needed]; // only on a size change
                fixed (byte* dst = _pixels)
                {
                    var src = data + plane.StartIndex;
                    if (stride == row) Buffer.MemoryCopy(src, dst, needed, needed);
                    else for (var y = 0; y < h; y++) Buffer.MemoryCopy(src + (long)y * stride, dst + (long)y * row, row, row);
                }
                _frameWidth = w;
                _frameHeight = h;
                return true;
            }
            finally { Marshal.Release(access); }
        }
        finally { Marshal.Release(unknown); }
    }

    // ---------- Frames (UI thread) ----------

    private void Present()
    {
        try
        {
            if (_closed || _reader is null) return;
            int w = _frameWidth, h = _frameHeight;
            if (_pixels.Length < w * h * 4) return;
            if (_bitmap is null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h)
            {
                _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
                _image.Source = _bitmap;
                var aspect = Math.Clamp((double)w / h, 0.5, 3);
                if (Math.Abs(aspect - _videoAspect) > 0.01) { _videoAspect = aspect; UpdateSize(); }
            }
            _bitmap.WritePixels(new Int32Rect(0, 0, w, h), _pixels, w * 4, 0);
            if (!_gotFrame) { _gotFrame = true; ShowMessage(null); }
        }
        catch (Exception ex) { Log.Error("Camera frame draw failed", ex); }
        finally { Volatile.Write(ref _busy, 0); }
    }
}
