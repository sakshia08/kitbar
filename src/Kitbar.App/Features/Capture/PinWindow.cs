// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Keyboard = System.Windows.Input.Keyboard;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kitbar.App.Features.Capture;

/// <summary>A screenshot floating above everything. Drag to move, wheel to zoom, Ctrl+wheel for transparency, Esc to close.</summary>
internal sealed class PinWindow : Window
{
    private readonly BitmapSource _image;
    private readonly ScaleTransform _zoom = new(1, 1);
    private double _scale = 1;

    public PinWindow(BitmapSource image, ScreenshotActions actions)
    {
        _image = image;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Pinned screenshot";

        var img = new Image { Source = image, Stretch = Stretch.Fill, LayoutTransform = _zoom };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        Content = new Border { BorderBrush = new SolidColorBrush(Color.FromArgb(0x90, 0x6E, 0x5B, 0xFF)), BorderThickness = new Thickness(1.5), Child = img };

        var menu = new ContextMenu();
        void Item(string text, Action a) { var mi = new MenuItem { Header = text }; mi.Click += (_, _) => a(); menu.Items.Add(mi); }
        Item("Copy", () => actions.Copy(_image));
        Item("Save…", () => actions.Save(_image, ask: true));
        Item("Edit", () => { actions.Edit(_image); Close(); });
        Item("Actual size", () => SetScale(1));
        Item("Close", Close);
        ContextMenu = menu;

        Loaded += (_, _) =>
        {
            // show at physical 1:1 on this display
            var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            img.Width = image.PixelWidth / dpi;
            img.Height = image.PixelHeight / dpi;
        };
        MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) { actions.Edit(_image); Close(); } else DragMove(); };
        MouseWheel += (_, e) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) Opacity = Math.Clamp(Opacity + (e.Delta > 0 ? 0.1 : -0.1), 0.2, 1);
            else SetScale(_scale * (e.Delta > 0 ? 1.1 : 1 / 1.1));
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    private void SetScale(double s)
    {
        _scale = Math.Clamp(s, 0.2, 4);
        _zoom.ScaleX = _zoom.ScaleY = _scale;
    }
}
