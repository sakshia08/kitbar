// SPDX-License-Identifier: GPL-3.0-or-later
using Kitbar.Core.Audio;
using Kitbar.Core.Layout;
using Kitbar.Core.Monitor;

namespace Kitbar.Tests;

public class DevicePriorityTests
{
    [Fact]
    public void Picks_first_preferred_device_that_is_present()
    {
        Assert.Equal("b", DevicePriority.Choose(["a", "b", "c"], ["c", "b"]));
    }

    [Fact]
    public void Returns_null_when_no_preferred_device_is_present()
    {
        Assert.Null(DevicePriority.Choose(["a"], ["x", "y"]));
        Assert.Null(DevicePriority.Choose([], ["x"]));
    }
}

public class LayoutMathTests
{
    private static readonly Box Screen = new(0, 0, 1200, 800);

    [Fact]
    public void Left_cycles_half_third_two_thirds()
    {
        Assert.Equal(new Box(0, 0, 600, 800), LayoutMath.Compute(LayoutAction.Left, Screen, default, 0, step: 0));
        Assert.Equal(new Box(0, 0, 400, 800), LayoutMath.Compute(LayoutAction.Left, Screen, default, 0, step: 1));
        Assert.Equal(new Box(0, 0, 800, 800), LayoutMath.Compute(LayoutAction.Left, Screen, default, 0, step: 2));
        Assert.Equal(new Box(0, 0, 600, 800), LayoutMath.Compute(LayoutAction.Left, Screen, default, 0, step: 3)); // wraps
    }

    [Fact]
    public void Right_and_corners()
    {
        Assert.Equal(new Box(600, 0, 600, 800), LayoutMath.Compute(LayoutAction.Right, Screen, default, 0, 0));
        Assert.Equal(new Box(800, 0, 400, 800), LayoutMath.Compute(LayoutAction.Right, Screen, default, 0, 1));
        Assert.Equal(new Box(600, 400, 600, 400), LayoutMath.Compute(LayoutAction.BottomRight, Screen, default, 0, 0));
        Assert.Equal(new Box(0, 0, 1200, 400), LayoutMath.Compute(LayoutAction.Top, Screen, default, 0, 0));
    }

    [Fact]
    public void Respects_work_area_offset_and_gaps()
    {
        var wa = new Box(100, 50, 1000, 600);
        // outer edges get the full gap, the shared middle edge gets half
        Assert.Equal(new Box(110, 60, 485, 580), LayoutMath.Compute(LayoutAction.Left, wa, default, 10, 0));
        Assert.Equal(new Box(110, 60, 980, 580), LayoutMath.Compute(LayoutAction.Maximize, wa, default, 10, 0));
    }

    [Fact]
    public void Center_keeps_size_and_clamps_to_work_area()
    {
        Assert.Equal(new Box(400, 250, 400, 300), LayoutMath.Compute(LayoutAction.Center, Screen, new Box(5, 5, 400, 300), 0, 0));
        Assert.Equal(new Box(0, 0, 1200, 800), LayoutMath.Compute(LayoutAction.Center, Screen, new Box(5, 5, 2000, 900), 0, 0));
    }

    [Fact]
    public void Almost_maximize_is_centered_90_percent()
    {
        Assert.Equal(new Box(60, 40, 1080, 720), LayoutMath.Compute(LayoutAction.AlmostMaximize, Screen, default, 0, 0));
    }

    [Fact]
    public void Next_step_only_advances_when_repeating_on_the_same_spot()
    {
        Assert.Equal(1, LayoutMath.NextStep(repeated: true, lastStep: 0, LayoutAction.Left));
        Assert.Equal(0, LayoutMath.NextStep(repeated: true, lastStep: 2, LayoutAction.Left));
        Assert.Equal(0, LayoutMath.NextStep(repeated: false, lastStep: 1, LayoutAction.Left));
        Assert.Equal(0, LayoutMath.NextStep(repeated: true, lastStep: 0, LayoutAction.Maximize));
    }

    [Fact]
    public void Move_to_other_display_keeps_relative_position()
    {
        var from = new Box(0, 0, 1000, 500);
        var to = new Box(1000, 0, 2000, 1000);
        Assert.Equal(new Box(1200, 100, 1000, 400), LayoutMath.Translate(new Box(100, 50, 500, 200), from, to));
    }
}

public class MonitorMathTests
{
    [Fact]
    public void Cpu_usage_from_time_deltas()
    {
        // kernel time includes idle time
        Assert.Equal(25, CpuMath.Usage(idle0: 0, kernel0: 0, user0: 0, idle1: 300, kernel1: 300, user1: 100), 3);
        Assert.Equal(0, CpuMath.Usage(0, 0, 0, 0, 0, 0));
    }

    [Fact]
    public void History_keeps_last_values()
    {
        var h = new History(3);
        foreach (var v in new[] { 1.0, 2, 3, 4 }) h.Add(v);
        Assert.Equal(new[] { 2.0, 3, 4 }, h.Values);
        Assert.Equal(4, h.Last);
        Assert.Equal(4, h.Max);
    }

    [Fact]
    public void Sustained_threshold_fires_once_after_duration()
    {
        var t = new SustainedThreshold(90, TimeSpan.FromSeconds(30));
        var start = new DateTime(2026, 1, 1, 12, 0, 0);
        Assert.False(t.Update(95, start));
        Assert.False(t.Update(95, start.AddSeconds(20)));
        Assert.True(t.Update(95, start.AddSeconds(31)));
        Assert.False(t.Update(95, start.AddSeconds(60))); // only once
        Assert.False(t.Update(50, start.AddSeconds(61))); // clears
        Assert.False(t.Update(95, start.AddSeconds(62)));
        Assert.True(t.Update(95, start.AddSeconds(93)));
    }

    [Fact]
    public void Below_threshold_mode()
    {
        var t = new SustainedThreshold(15, TimeSpan.Zero, fireWhenAbove: false);
        Assert.False(t.Update(50, DateTime.Now));
        Assert.True(t.Update(10, DateTime.Now));
    }

    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(1023L, "1023 B")]
    [InlineData(1536L, "1.5 KB")]
    [InlineData(5L * 1024 * 1024 * 1024, "5 GB")]
    public void Formats_bytes(long bytes, string expected) => Assert.Equal(expected, Units.Bytes(bytes));

    [Theory]
    [InlineData(5, "5")]
    [InlineData(42.4, "42")]
    [InlineData(100, "99")]
    [InlineData(1500, "1k")]
    public void Compact_tray_text_fits_two_characters(double value, string expected) => Assert.Equal(expected, Units.Compact(value));
}
