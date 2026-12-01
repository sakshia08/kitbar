// SPDX-License-Identifier: GPL-3.0-or-later
namespace Kitbar.Core.Layout;

public readonly record struct Box(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public bool Contains(double x, double y) => x >= X && x < Right && y >= Y && y < Bottom;
}

public enum LayoutAction
{
    Left, Right, Top, Bottom, TopLeft, TopRight, BottomLeft, BottomRight,
    Maximize, AlmostMaximize, Center,
}

/// <summary>Pure window-placement math. Pressing an edge action again cycles ½ → ⅓ → ⅔.</summary>
public static class LayoutMath
{
    private static readonly double[] EdgeFractions = [1 / 2.0, 1 / 3.0, 2 / 3.0];

    public static int StepCount(LayoutAction action) =>
        action is LayoutAction.Left or LayoutAction.Right or LayoutAction.Top or LayoutAction.Bottom ? EdgeFractions.Length : 1;

    public static int NextStep(bool repeated, int lastStep, LayoutAction action) =>
        repeated ? (lastStep + 1) % StepCount(action) : 0;

    public static Box Compute(LayoutAction action, Box wa, Box current, double gap, int step)
    {
        double f = EdgeFractions[((step % EdgeFractions.Length) + EdgeFractions.Length) % EdgeFractions.Length];
        Box region = action switch
        {
            LayoutAction.Left => new Box(wa.X, wa.Y, wa.Width * f, wa.Height),
            LayoutAction.Right => new Box(wa.Right - wa.Width * f, wa.Y, wa.Width * f, wa.Height),
            LayoutAction.Top => new Box(wa.X, wa.Y, wa.Width, wa.Height * f),
            LayoutAction.Bottom => new Box(wa.X, wa.Bottom - wa.Height * f, wa.Width, wa.Height * f),
            LayoutAction.TopLeft => new Box(wa.X, wa.Y, wa.Width / 2, wa.Height / 2),
            LayoutAction.TopRight => new Box(wa.X + wa.Width / 2, wa.Y, wa.Width / 2, wa.Height / 2),
            LayoutAction.BottomLeft => new Box(wa.X, wa.Y + wa.Height / 2, wa.Width / 2, wa.Height / 2),
            LayoutAction.BottomRight => new Box(wa.X + wa.Width / 2, wa.Y + wa.Height / 2, wa.Width / 2, wa.Height / 2),
            LayoutAction.Maximize => wa,
            LayoutAction.AlmostMaximize => new Box(wa.X + wa.Width * 0.05, wa.Y + wa.Height * 0.05, wa.Width * 0.9, wa.Height * 0.9),
            LayoutAction.Center => CenterBox(wa, current),
            _ => current,
        };
        return action is LayoutAction.Center or LayoutAction.AlmostMaximize ? region : Inset(region, wa, gap);
    }

    /// <summary>Same relative position and size on another display's work area.</summary>
    public static Box Translate(Box current, Box from, Box to)
    {
        double sx = to.Width / from.Width, sy = to.Height / from.Height;
        var w = Math.Min(current.Width * sx, to.Width);
        var h = Math.Min(current.Height * sy, to.Height);
        var x = to.X + (current.X - from.X) * sx;
        var y = to.Y + (current.Y - from.Y) * sy;
        x = Math.Clamp(x, to.X, to.Right - w);
        y = Math.Clamp(y, to.Y, to.Bottom - h);
        return new Box(x, y, w, h);
    }

    private static Box CenterBox(Box wa, Box current)
    {
        var w = Math.Min(current.Width, wa.Width);
        var h = Math.Min(current.Height, wa.Height);
        return new Box(wa.X + (wa.Width - w) / 2, wa.Y + (wa.Height - h) / 2, w, h);
    }

    /// <summary>Full gap on edges touching the work area, half a gap on shared inner edges.</summary>
    private static Box Inset(Box r, Box wa, double gap)
    {
        if (gap <= 0) return r;
        const double eps = 0.5;
        double l = Math.Abs(r.X - wa.X) < eps ? gap : gap / 2;
        double t = Math.Abs(r.Y - wa.Y) < eps ? gap : gap / 2;
        double rr = Math.Abs(r.Right - wa.Right) < eps ? gap : gap / 2;
        double b = Math.Abs(r.Bottom - wa.Bottom) < eps ? gap : gap / 2;
        return new Box(r.X + l, r.Y + t, r.Width - l - rr, r.Height - t - b);
    }
}
