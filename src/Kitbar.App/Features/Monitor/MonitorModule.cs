// SPDX-License-Identifier: GPL-3.0-or-later
using System.Drawing;
using System.Drawing.Text;
using System.Windows;
using DrawingContext = System.Windows.Media.DrawingContext;
using StreamGeometry = System.Windows.Media.StreamGeometry;
using Color = System.Drawing.Color;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Kitbar.Core.Monitor;
using Forms = System.Windows.Forms;
using Media = System.Windows.Media;

namespace Kitbar.App.Features.Monitor;

public sealed class MonitorSettings
{
    public bool ShowInTray { get; set; }
    public bool AlertEnabled { get; set; } = true;
    public double? AlertThreshold { get; set; }
}

/// <summary>One system-monitor metric: sampled in the background, graphed in the panel, optionally shown as a tray number.</summary>
public sealed class MonitorModule(FeatureContext ctx, string id, Func<MetricSource> createSource) : FeatureModule<MonitorSettings>(ctx, id)
{
    private MetricSource? _source;
    private CancellationTokenSource? _cts;
    private readonly History _history = new(60);
    private Reading? _reading;
    private ReadoutIcon? _readout;
    private SustainedThreshold? _alert;

    private double Threshold => Settings.AlertThreshold ?? _source?.Alert?.DefaultThreshold ?? 0;

    protected override void OnStart()
    {
        _source = createSource();
        if (_source.Alert is { } rule) _alert = new SustainedThreshold(Threshold, rule.Duration, rule.Above);
        UpdateReadout();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var source = _source;
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(source.Interval);
            do
            {
                try
                {
                    var r = source.Sample();
                    _ = Ctx.Dispatcher.BeginInvoke(() => Apply(r));
                }
                catch (Exception ex) { Log.Error($"{source.Title} sample failed", ex); }
            }
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
        }, token).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    protected override void OnStop()
    {
        _cts?.Cancel();
        _cts = null;
        _readout?.Dispose();
        _readout = null;
        var s = _source;
        _source = null;
        // let an in-flight sample finish before releasing native handles
        Task.Delay(2000).ContinueWith(_ => s?.Dispose(), TaskScheduler.Default);
    }

    private void Apply(Reading r)
    {
        if (!IsRunning) return;
        _reading = r;
        _history.Add(r.Graph);
        if (_readout is not null && r.Percent is { } p) _readout.Update(p, $"{_source?.Title}: {r.Value}");
        if (Settings.AlertEnabled && _alert is not null && _source?.Alert is { } rule && r.Percent is { } v)
        {
            _alert.Threshold = Threshold;
            if (_alert.Update(v, DateTime.Now))
                Ctx.Tray.Notify($"{_source.Title} alert", string.Format(rule.Message, Threshold, _source.AlertSubject));
        }
        NotifyUpdated();
    }

    private void UpdateReadout()
    {
        bool want = Settings.ShowInTray && _source?.HasTrayReadout == true;
        if (want && _readout is null) _readout = new ReadoutIcon(_source!.Title);
        else if (!want && _readout is not null) { _readout.Dispose(); _readout = null; }
    }

    public override FrameworkElement CreateTile()
    {
        var value = Ui.Label("…", bold: true);
        value.FontSize = 15;
        var detail = Ui.Muted("");
        var spark = new Sparkline { Height = 36, Margin = new Thickness(0, 6, 0, 2) };
        return Bind(Ui.Stack(value, spark, detail), () =>
        {
            if (_reading is null) return;
            value.Text = _reading.Value;
            detail.Text = _reading.Detail;
            detail.Visibility = _reading.Detail.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            spark.Set(_history.Values, _source?.GraphMax);
        });
    }

    public override FrameworkElement CreateSettings()
    {
        var source = _source;
        var items = Ui.Stack();
        if (source?.HasTrayReadout == true)
            items.Children.Add(Ui.Toggle("Show the live number in the taskbar tray", Settings.ShowInTray, v => { Settings.ShowInTray = v; SaveSettings(); UpdateReadout(); }));
        if (source?.Alert is { } rule)
        {
            items.Children.Add(Ui.Toggle(rule.Label, Settings.AlertEnabled, v => { Settings.AlertEnabled = v; SaveSettings(); }));
            var choices = rule.Above ? new double[] { 70, 80, 90, 95 } : [5, 10, 15, 20, 30];
            if (!choices.Contains(Threshold)) choices = [.. choices, Threshold];
            items.Children.Add(Ui.Row("Limit", Ui.Combo(choices.Order(), Threshold, t => $"{t:0}%", t => { Settings.AlertThreshold = t; SaveSettings(); })));
        }
        if (items.Children.Count == 0) items.Children.Add(Ui.Muted("Shown in the panel. Nothing else to configure."));
        return Ui.Card(items);
    }
}

/// <summary>A small line graph.</summary>
public sealed class Sparkline : FrameworkElement
{
    private IReadOnlyList<double> _values = [];
    private double? _max;

    public void Set(IReadOnlyList<double> values, double? max) { _values = values; _max = max; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        var accent = (Media.Brush)Application.Current.Resources[Theme.Accent];
        var stroke = new Media.Pen(accent, 1.5);
        dc.DrawRectangle(Media.Brushes.Transparent, null, new Rect(0, 0, w, h));
        if (_values.Count < 2 || w <= 0) return;
        double max = _max ?? Math.Max(1, _values.Max() * 1.15);
        double step = w / 59.0;
        double x0 = w - (_values.Count - 1) * step;
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(new System.Windows.Point(x0, h), true, true);
            for (int i = 0; i < _values.Count; i++)
                g.LineTo(new System.Windows.Point(x0 + i * step, h - Math.Clamp(_values[i] / max, 0, 1) * (h - 2) - 1), true, true);
            g.LineTo(new System.Windows.Point(w, h), false, false);
        }
        geo.Freeze();
        var fill = accent.Clone();
        fill.Opacity = 0.18;
        dc.DrawGeometry(fill, stroke, geo);
    }
}

/// <summary>An extra tray icon that draws a number (e.g. CPU %) colored by level.</summary>
public sealed class ReadoutIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private IntPtr _handle;
    private string _lastText = "";

    public ReadoutIcon(string title)
    {
        _icon = new Forms.NotifyIcon { Text = title, Visible = true };
        Update(0, title);
    }

    public void Update(double percent, string tooltip)
    {
        _icon.Text = tooltip.Length > 127 ? tooltip[..127] : tooltip;
        var text = Units.Compact(percent);
        var color = percent >= 85 ? Color.FromArgb(232, 17, 35) : percent >= 60 ? Color.FromArgb(230, 150, 0) : Color.FromArgb(70, 70, 78);
        var key = text + color.ToArgb();
        if (key == _lastText) return;
        _lastText = key;

        var size = Forms.SystemInformation.SmallIconSize;
        using var bmp = new Bitmap(size.Width, size.Height);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var bg = new SolidBrush(color);
            g.FillRectangle(bg, 0, 0, size.Width, size.Height);
            using var font = new Font("Segoe UI", size.Height * (text.Length > 1 ? 0.62f : 0.72f), System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
            using var fg = new SolidBrush(Color.White);
            var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(text, font, fg, new RectangleF(0, 0, size.Width, size.Height + 1), fmt);
        }
        var old = _handle;
        _handle = bmp.GetHicon();
        _icon.Icon = Icon.FromHandle(_handle);
        if (old != IntPtr.Zero) Native.DestroyIcon(old);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        if (_handle != IntPtr.Zero) Native.DestroyIcon(_handle);
    }
}
