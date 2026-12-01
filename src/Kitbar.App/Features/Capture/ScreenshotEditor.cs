// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Keyboard = System.Windows.Input.Keyboard;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kitbar.App.UI;
using Path = System.Windows.Shapes.Path;
using Polyline = System.Windows.Shapes.Polyline;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace Kitbar.App.Features.Capture;

/// <summary>Annotate a screenshot: arrow, box, highlight, pen, text, pixelate (real redaction), crop; then copy, save or pin.</summary>
internal sealed class ScreenshotEditor : Window
{
    private enum Tool { Arrow, Box, Highlight, Pen, Text, Pixelate, Crop }

    private static readonly Color[] Palette =
    [
        Color.FromRgb(0xE8, 0x11, 0x23), Color.FromRgb(0xFF, 0xB9, 0x00), Color.FromRgb(0x10, 0x89, 0x3E),
        Color.FromRgb(0x00, 0x78, 0xD4), Color.FromRgb(0x10, 0x10, 0x10), Color.FromRgb(0xFF, 0xFF, 0xFF),
    ];

    private readonly ScreenshotActions _actions;
    private readonly Grid _surface = new();
    private readonly Image _baseImage = new() { Stretch = Stretch.None };
    private readonly Canvas _layer = new() { Background = Brushes.Transparent, ClipToBounds = true };
    private readonly Rectangle _cropPreview = new() { Stroke = Brushes.White, StrokeDashArray = [4, 3], StrokeThickness = 1.5, Fill = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), Visibility = Visibility.Collapsed };
    private readonly Stack<Action> _undo = new();
    private readonly Dictionary<Tool, ToggleButton> _toolButtons = new();
    private BitmapSource _base;
    private Tool _tool = Tool.Arrow;
    private Color _color = Palette[0];
    private double _thickness = 4;
    private Point _start;
    private FrameworkElement? _drawing;
    private bool _dragging;

    public ScreenshotEditor(BitmapSource image, ScreenshotActions actions)
    {
        _base = image;
        _actions = actions;
        Title = "Screenshot";
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/kitbar.ico"));
        Ui.ApplyWindowBackground(this);
        var wa = SystemParameters.WorkArea;
        Width = Math.Min(Math.Max(image.PixelWidth + 60, 860), wa.Width * 0.95);
        Height = Math.Min(Math.Max(image.PixelHeight + 150, 420), wa.Height * 0.95);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _baseImage.Source = image;
        RenderOptions.SetBitmapScalingMode(_baseImage, BitmapScalingMode.HighQuality);
        SetSurfaceSize();
        _surface.Children.Add(_baseImage);
        _surface.Children.Add(_layer);
        _surface.Children.Add(new Canvas { IsHitTestVisible = false, Children = { _cropPreview } });
        _layer.MouseLeftButtonDown += OnDown;
        _layer.MouseMove += OnMove;
        _layer.MouseLeftButtonUp += OnUp;

        var view = new Viewbox { Child = _surface, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(16) };
        var root = new DockPanel();
        var bar = Toolbar();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(view);
        Content = root;

        PreviewKeyDown += OnKey;
        SelectTool(Tool.Arrow);
    }

    private void SetSurfaceSize()
    {
        _surface.Width = _base.PixelWidth;
        _surface.Height = _base.PixelHeight;
    }

    // ---------------- toolbar

    private FrameworkElement Toolbar()
    {
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (tool, label, key) in new[]
                 {
                     (Tool.Arrow, "Arrow", "A"), (Tool.Box, "Box", "R"), (Tool.Highlight, "Highlight", "H"), (Tool.Pen, "Pen", "P"),
                     (Tool.Text, "Text", "T"), (Tool.Pixelate, "Pixelate", "B"), (Tool.Crop, "Crop", "C"),
                 })
        {
            var b = new ToggleButton { Content = label, ToolTip = $"{label} ({key})", Padding = new Thickness(10, 4, 10, 5), Margin = new Thickness(0, 0, 4, 0) };
            b.Click += (_, _) => SelectTool(tool);
            _toolButtons[tool] = b;
            tools.Children.Add(b);
        }
        var colors = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var c in Palette)
        {
            var swatch = new Button
            {
                Width = 22, Height = 22, Margin = new Thickness(0, 0, 4, 0), Padding = new Thickness(0),
                Content = new Border { Background = new SolidColorBrush(c), Width = 16, Height = 16, CornerRadius = new CornerRadius(8), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) },
            };
            swatch.Click += (_, _) => _color = c;
            colors.Children.Add(swatch);
        }
        var size = Ui.Combo([2.0, 4.0, 8.0], _thickness, t => t switch { 2 => "Thin", 4 => "Medium", _ => "Thick" }, t => _thickness = t);
        size.MinWidth = 100;
        size.Margin = new Thickness(8, 0, 0, 0);

        var right = Ui.Horizontal(
            Ui.Button("Undo", Undo),
            Ui.Button("Copy", () => { _actions.Copy(Render()); Close(); }, accent: true),
            Ui.Button("Save", () => { if (_actions.Save(Render(), ask: false)) Close(); }),
            Ui.Button("Save as…", () => { if (_actions.Save(Render(), ask: true)) Close(); }),
            Ui.Button("Pin", () => { _actions.Pin(Render()); Close(); }));
        // Tools on the first line, actions on the second, so nothing overlaps in a narrow window.
        var actions = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(right, Dock.Right);
        actions.Children.Add(right);
        actions.Children.Add(Ui.Muted("A R H P T B C pick tools · Ctrl+Z undo · Esc close"));
        var toolRow = new WrapPanel();
        toolRow.Children.Add(tools);
        toolRow.Children.Add(colors);
        toolRow.Children.Add(size);
        return new StackPanel { Margin = new Thickness(12, 10, 12, 4), Children = { toolRow, actions } };
    }

    private void SelectTool(Tool tool)
    {
        _tool = tool;
        foreach (var (t, b) in _toolButtons) b.IsChecked = t == tool;
        _layer.Cursor = tool == Tool.Text ? Cursors.IBeam : Cursors.Cross;
    }

    // ---------------- drawing

    private Brush Stroke => new SolidColorBrush(_color);

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        _start = e.GetPosition(_layer);
        if (_tool == Tool.Text) { StartText(_start); e.Handled = true; return; }
        _dragging = true;
        _layer.CaptureMouse();
        _drawing = _tool switch
        {
            Tool.Pen => new Polyline { Stroke = Stroke, StrokeThickness = _thickness, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Points = { _start } },
            Tool.Box => new Rectangle { Stroke = Stroke, StrokeThickness = _thickness, RadiusX = 3, RadiusY = 3 },
            Tool.Highlight => new Rectangle { Fill = new SolidColorBrush(Color.FromArgb(0x66, _color.R, _color.G, _color.B)) },
            Tool.Arrow => new Path { Fill = Stroke, Stroke = Stroke, StrokeThickness = _thickness, StrokeLineJoin = PenLineJoin.Round, StrokeEndLineCap = PenLineCap.Round, StrokeStartLineCap = PenLineCap.Round },
            Tool.Pixelate => new Rectangle { Stroke = Brushes.White, StrokeDashArray = [3, 2], StrokeThickness = 1 },
            _ => null,
        };
        if (_tool == Tool.Crop) { _cropPreview.Visibility = Visibility.Visible; UpdateRect(_cropPreview, _start, _start); }
        if (_drawing is not null) _layer.Children.Add(_drawing);
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        var p = Clamp(e.GetPosition(_layer));
        switch (_drawing)
        {
            case Polyline line: line.Points.Add(p); break;
            case Path arrow: arrow.Data = Arrow(_start, p, _thickness); break;
            case Rectangle rect: UpdateRect(rect, _start, p); break;
        }
        if (_tool == Tool.Crop) UpdateRect(_cropPreview, _start, p);
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        _layer.ReleaseMouseCapture();
        var end = Clamp(e.GetPosition(_layer));
        var r = new Rect(_start, end);
        if (_tool == Tool.Crop)
        {
            _cropPreview.Visibility = Visibility.Collapsed;
            if (r.Width > 4 && r.Height > 4) ApplyCrop(r);
            return;
        }
        if (_drawing is null) return;
        if (_tool == Tool.Pixelate)
        {
            _layer.Children.Remove(_drawing);
            _drawing = null;
            if (r.Width < 3 || r.Height < 3) return;
            var px = Pixelated(r);
            Canvas.SetLeft(px, r.X);
            Canvas.SetTop(px, r.Y);
            _layer.Children.Insert(0, px); // under other annotations
            _undo.Push(() => _layer.Children.Remove(px));
            return;
        }
        var added = _drawing;
        _drawing = null;
        _undo.Push(() => _layer.Children.Remove(added));
    }

    private Point Clamp(Point p) => new(Math.Clamp(p.X, 0, _surface.Width), Math.Clamp(p.Y, 0, _surface.Height));

    private static void UpdateRect(Rectangle rect, Point a, Point b)
    {
        var r = new Rect(a, b);
        Canvas.SetLeft(rect, r.X);
        Canvas.SetTop(rect, r.Y);
        rect.Width = r.Width;
        rect.Height = r.Height;
    }

    private static Geometry Arrow(Point from, Point to, double thickness)
    {
        var g = new StreamGeometry();
        var v = to - from;
        double len = v.Length;
        using (var ctx = g.Open())
        {
            if (len < 1) return g;
            v.Normalize();
            double head = Math.Min(len * 0.45, 10 + thickness * 3);
            var basePoint = to - v * head;
            var normal = new Vector(-v.Y, v.X) * head * 0.55;
            ctx.BeginFigure(from, false, false);
            ctx.LineTo(basePoint, true, true);
            ctx.BeginFigure(to, true, true);
            ctx.LineTo(basePoint + normal, true, true);
            ctx.LineTo(basePoint - normal, true, true);
        }
        g.Freeze();
        return g;
    }

    /// <summary>Real redaction: the area is replaced by a few big blocks, so the original pixels are gone from the output.</summary>
    private Image Pixelated(Rect r)
    {
        int x = (int)r.X, y = (int)r.Y, w = Math.Max(1, (int)r.Width), h = Math.Max(1, (int)r.Height);
        var crop = ScreenCapture.Crop(_base, x, y, w, h);
        double block = Math.Max(8, Math.Min(w, h) / 6.0);
        var small = new TransformedBitmap(crop, new ScaleTransform(Math.Max(1, w / block) / w, Math.Max(1, h / block) / h));
        small.Freeze();
        var img = new Image { Source = small, Width = w, Height = h, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
        return img;
    }

    private void StartText(Point at)
    {
        var box = new TextBox
        {
            FontSize = 10 + _thickness * 3, Foreground = Stroke, Background = Brushes.Transparent, BorderThickness = new Thickness(1),
            BorderBrush = Brushes.White, MinWidth = 40, AcceptsReturn = true, FontWeight = FontWeights.SemiBold,
        };
        Canvas.SetLeft(box, at.X);
        Canvas.SetTop(box, at.Y);
        _layer.Children.Add(box);
        box.Loaded += (_, _) => box.Focus();
        void Commit()
        {
            if (!_layer.Children.Contains(box)) return;
            _layer.Children.Remove(box);
            if (string.IsNullOrWhiteSpace(box.Text)) return;
            var text = new TextBlock { Text = box.Text, FontSize = box.FontSize, Foreground = box.Foreground, FontWeight = box.FontWeight, Padding = new Thickness(2, 1, 2, 1) };
            Canvas.SetLeft(text, at.X);
            Canvas.SetTop(text, at.Y);
            _layer.Children.Add(text);
            _undo.Push(() => _layer.Children.Remove(text));
        }
        box.LostFocus += (_, _) => Commit();
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0) { e.Handled = true; Commit(); }
            if (e.Key == Key.Escape) { e.Handled = true; box.Text = ""; Commit(); }
        };
    }

    private void ApplyCrop(Rect r)
    {
        var flattened = Render();
        var previousBase = _base;
        var previousChildren = _layer.Children.Cast<UIElement>().ToList();
        _base = ScreenCapture.Crop(flattened, (int)r.X, (int)r.Y, (int)Math.Max(1, r.Width), (int)Math.Max(1, r.Height));
        _baseImage.Source = _base;
        _layer.Children.Clear();
        SetSurfaceSize();
        _undo.Push(() =>
        {
            _base = previousBase;
            _baseImage.Source = previousBase;
            _layer.Children.Clear();
            foreach (var c in previousChildren) _layer.Children.Add(c);
            SetSurfaceSize();
        });
    }

    private void Undo()
    {
        if (_undo.Count > 0) _undo.Pop()();
    }

    /// <summary>The image with annotations, at the screenshot's own pixel size.</summary>
    public BitmapSource Render()
    {
        Keyboard.ClearFocus(); // commit any text being typed
        int w = _base.PixelWidth, h = _base.PixelHeight;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(_base, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(_layer) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, w, h) }, null, new Rect(0, 0, w, h));
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Z when ctrl: Undo(); break;
            case Key.C when ctrl: _actions.Copy(Render()); Close(); break;
            case Key.S when ctrl: if (_actions.Save(Render(), ask: (Keyboard.Modifiers & ModifierKeys.Shift) != 0)) Close(); break;
            case Key.A: SelectTool(Tool.Arrow); break;
            case Key.R: SelectTool(Tool.Box); break;
            case Key.H: SelectTool(Tool.Highlight); break;
            case Key.P: SelectTool(Tool.Pen); break;
            case Key.T: SelectTool(Tool.Text); break;
            case Key.B: SelectTool(Tool.Pixelate); break;
            case Key.C: SelectTool(Tool.Crop); break;
            default: return;
        }
        e.Handled = true;
    }
}

/// <summary>What the editor and pins can do with a finished image (implemented by the screenshot feature).</summary>
internal interface ScreenshotActions
{
    void Copy(BitmapSource image);
    bool Save(BitmapSource image, bool ask);
    void Pin(BitmapSource image);
    void Edit(BitmapSource image);
}
