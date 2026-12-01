// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;

namespace Kitbar.Core.Monitor;

public static class CpuMath
{
    /// <summary>CPU busy percentage from two GetSystemTimes samples (kernel time includes idle time).</summary>
    public static double Usage(ulong idle0, ulong kernel0, ulong user0, ulong idle1, ulong kernel1, ulong user1)
    {
        double idle = idle1 - idle0;
        double total = (kernel1 - kernel0) + (user1 - user0);
        if (total <= 0) return 0;
        return Math.Clamp((1 - idle / total) * 100, 0, 100);
    }
}

/// <summary>Fixed-size history of samples for sparklines.</summary>
public sealed class History(int capacity)
{
    private readonly Queue<double> _values = new();

    public int Capacity { get; } = capacity;
    public IReadOnlyList<double> Values => _values.ToArray();
    public double Last { get; private set; }
    public double Max => _values.Count == 0 ? 0 : _values.Max();

    public void Add(double value)
    {
        _values.Enqueue(value);
        while (_values.Count > Capacity) _values.Dequeue();
        Last = value;
    }
}

/// <summary>Fires once when a value stays past a threshold for a duration; re-arms when it comes back.</summary>
public sealed class SustainedThreshold(double threshold, TimeSpan duration, bool fireWhenAbove = true)
{
    private DateTime? _since;
    private bool _fired;

    public double Threshold { get; set; } = threshold;

    public bool Update(double value, DateTime now)
    {
        bool past = fireWhenAbove ? value >= Threshold : value <= Threshold;
        if (!past) { _since = null; _fired = false; return false; }
        _since ??= now;
        if (_fired || now - _since.Value < duration) return false;
        _fired = true;
        return true;
    }
}

public static class Units
{
    private static readonly string[] Sizes = ["B", "KB", "MB", "GB", "TB", "PB"];

    public static string Bytes(double bytes)
    {
        int i = 0;
        double v = Math.Max(0, bytes);
        while (v >= 1024 && i < Sizes.Length - 1) { v /= 1024; i++; }
        var format = i == 0 || v >= 100 ? "0" : "0.#";
        return v.ToString(format, CultureInfo.InvariantCulture) + " " + Sizes[i];
    }

    public static string Rate(double bytesPerSecond) => Bytes(bytesPerSecond) + "/s";

    public static string Duration(TimeSpan t) =>
        t.TotalMinutes < 1 ? "<1 min" : t.TotalHours < 1 ? $"{(int)t.TotalMinutes} min" : $"{(int)t.TotalHours} h {t.Minutes} min";

    /// <summary>At most two characters, for drawing inside a 16×16 tray icon.</summary>
    public static string Compact(double value)
    {
        if (value >= 1000) return Math.Min(9, (int)(value / 1000)) + "k";
        return Math.Clamp((int)Math.Round(value), 0, 99).ToString(CultureInfo.InvariantCulture);
    }
}
