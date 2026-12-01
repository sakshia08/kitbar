// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using Ellipse = System.Windows.Shapes.Ellipse;
using Path = System.Windows.Shapes.Path;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace Kitbar.App.Features.Island;

/// <summary>Little bars that move with the sound (output peak meter), animated only while visible and playing.</summary>
internal sealed class EqualizerBars : Canvas
{
    private static readonly double[] Shape = [0.65, 1.0, 0.8, 0.55];
    private readonly Rectangle[] _bars = new Rectangle[4];
    private readonly double[] _level = new double[4];
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
    private MMDevice? _device;
    private DateTime _deviceAt;
    private double _phase;
    private bool _active;

    public EqualizerBars()
    {
        Width = 22;
        Height = 16;
        for (int i = 0; i < _bars.Length; i++)
        {
            _bars[i] = new Rectangle { Width = 3.5, RadiusX = 1.5, RadiusY = 1.5, Fill = IslandStyle.Accent };
            SetLeft(_bars[i], i * 5.5);
            Children.Add(_bars[i]);
        }
        _timer.Tick += (_, _) => Tick();
        IsVisibleChanged += (_, _) => Update();
        Unloaded += (_, _) => { _timer.Stop(); _device?.Dispose(); _device = null; };
        Tick();
    }

    /// <summary>Animate only while music plays.</summary>
    public bool Active { get => _active; set { _active = value; Update(); } }

    private void Update()
    {
        if (_active && IsVisible) _timer.Start(); else { _timer.Stop(); Tick(); }
    }

    private float Peak()
    {
        try
        {
            if (_device is null || DateTime.UtcNow - _deviceAt > TimeSpan.FromSeconds(10))
            {
                _device?.Dispose();
                using var en = new MMDeviceEnumerator();
                _device = en.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia) ? en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia) : null;
                _deviceAt = DateTime.UtcNow;
            }
            return _device?.AudioMeterInformation.MasterPeakValue ?? 0;
        }
        catch (COMException) { _device = null; return 0; }
    }

    private void Tick()
    {
        float peak = _active ? Peak() : 0;
        _phase += 0.45;
        for (int i = 0; i < _bars.Length; i++)
        {
            double wobble = 0.75 + 0.25 * Math.Sin(_phase * (1.1 + i * 0.37) + i);
            double target = Math.Clamp(Math.Sqrt(peak) * Shape[i] * wobble, 0.12, 1);
            _level[i] += (target - _level[i]) * (target > _level[i] ? 0.6 : 0.25);
            double h = Math.Max(2.5, _level[i] * Height);
            _bars[i].Height = h;
            SetTop(_bars[i], Height - h);
        }
    }
}

/// <summary>A tiny friend that reacts: smiles with music, perks up on alerts, dozes when you're away.</summary>
internal sealed class CompanionFace : Canvas
{
    public enum Mood { Calm, Happy, Alert, Sleepy }

    private readonly Ellipse _leftEye = Eye(), _rightEye = Eye();
    private readonly Path _mouth = new() { Stroke = Brushes.White, StrokeThickness = 1.6, StrokeEndLineCap = PenLineCap.Round, StrokeStartLineCap = PenLineCap.Round };
    private readonly TextBlock _z = new() { Text = "z", Foreground = IslandStyle.Muted, FontSize = 9, Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer _blink = new() { Interval = TimeSpan.FromSeconds(4) };
    private Mood _mood = Mood.Calm;

    public CompanionFace()
    {
        Width = 22;
        Height = 22;
        var head = new Ellipse { Width = 22, Height = 22, Fill = IslandStyle.Accent };
        Children.Add(head);
        SetLeft(_leftEye, 6); SetTop(_leftEye, 7);
        SetLeft(_rightEye, 13); SetTop(_rightEye, 7);
        Children.Add(_leftEye);
        Children.Add(_rightEye);
        Children.Add(_mouth);
        SetLeft(_z, 18); SetTop(_z, -6);
        Children.Add(_z);
        _blink.Tick += async (_, _) =>
        {
            if (_mood == Mood.Sleepy) return;
            _leftEye.Height = _rightEye.Height = 1;
            await Task.Delay(140);
            Apply();
        };
        Loaded += (_, _) => _blink.Start();
        Unloaded += (_, _) => _blink.Stop();
        Apply();
    }

    private static Ellipse Eye() => new() { Width = 3, Height = 3.5, Fill = Brushes.White };

    public void SetMood(Mood mood)
    {
        if (mood == _mood) return;
        _mood = mood;
        Apply();
    }

    private void Apply()
    {
        double eye = _mood switch { Mood.Alert => 5, Mood.Sleepy => 1, _ => 3.5 };
        _leftEye.Height = _rightEye.Height = eye;
        SetTop(_leftEye, 9 - eye / 2);
        SetTop(_rightEye, 9 - eye / 2);
        _mouth.Data = _mood switch
        {
            Mood.Happy => Geometry.Parse("M 7,13.5 Q 11,17.5 15,13.5"),
            Mood.Alert => Geometry.Parse("M 9.5,14.5 A 1.6,1.6 0 1 0 12.5,14.5 A 1.6,1.6 0 1 0 9.5,14.5"),
            Mood.Sleepy => Geometry.Parse("M 8.5,15 L 13.5,15"),
            _ => Geometry.Parse("M 8,14.5 Q 11,16 14,14.5"),
        };
        _z.Visibility = _mood == Mood.Sleepy ? Visibility.Visible : Visibility.Collapsed;
    }
}
