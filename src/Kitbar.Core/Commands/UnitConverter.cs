// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Text.RegularExpressions;

namespace Kitbar.Core.Commands;

/// <summary>Converts "5 km to mi" style queries between units of the same dimension.</summary>
public static partial class UnitConverter
{
    [GeneratedRegex(@"^\s*(?<n>[-+]?(?:\d+(?:\.\d*)?|\.\d+))\s*(?<from>[a-z°/]+)(?:\s+(?:to|in|as)\s+|\s*=\s*)(?<to>[a-z°/]+)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Query();

    private enum Dim { Length, Mass, Temperature, Volume, Data, Time, Speed }

    /// <summary>A unit as base = value * Factor + Offset.</summary>
    private readonly record struct Unit(Dim Dim, double Factor, double Offset = 0);

    private static readonly Dictionary<string, Unit> Units = Build();

    private static Dictionary<string, Unit> Build()
    {
        var d = new Dictionary<string, Unit>(StringComparer.OrdinalIgnoreCase);
        void Add(Unit u, params string[] names) { foreach (var n in names) d[n] = u; }

        // Length (base: metre)
        Add(new(Dim.Length, 1000), "km", "kilometer", "kilometers", "kilometre", "kilometres");
        Add(new(Dim.Length, 1), "m", "meter", "meters", "metre", "metres");
        Add(new(Dim.Length, 0.01), "cm", "centimeter", "centimeters", "centimetre", "centimetres");
        Add(new(Dim.Length, 0.001), "mm", "millimeter", "millimeters", "millimetre", "millimetres");
        Add(new(Dim.Length, 1609.344), "mi", "mile", "miles");
        Add(new(Dim.Length, 0.9144), "yd", "yard", "yards");
        Add(new(Dim.Length, 0.3048), "ft", "foot", "feet");
        Add(new(Dim.Length, 0.0254), "in", "inch", "inches");

        // Mass (base: gram)
        Add(new(Dim.Mass, 1000), "kg", "kilogram", "kilograms", "kilo", "kilos");
        Add(new(Dim.Mass, 1), "g", "gram", "grams");
        Add(new(Dim.Mass, 453.59237), "lb", "lbs", "pound", "pounds");
        Add(new(Dim.Mass, 28.349523125), "oz", "ounce", "ounces");

        // Temperature (base: kelvin)
        Add(new(Dim.Temperature, 1, 273.15), "c", "°c", "celsius");
        Add(new(Dim.Temperature, 5.0 / 9.0, 273.15 - 32 * 5.0 / 9.0), "f", "°f", "fahrenheit");
        Add(new(Dim.Temperature, 1), "k", "kelvin");

        // Volume (base: litre)
        Add(new(Dim.Volume, 1), "l", "liter", "liters", "litre", "litres");
        Add(new(Dim.Volume, 0.001), "ml", "milliliter", "milliliters", "millilitre", "millilitres");
        Add(new(Dim.Volume, 3.785411784), "gal", "gallon", "gallons");

        // Data (base: byte)
        Add(new(Dim.Data, 1), "b", "byte", "bytes");
        Add(new(Dim.Data, 1e3), "kb", "kilobyte", "kilobytes");
        Add(new(Dim.Data, 1e6), "mb", "megabyte", "megabytes");
        Add(new(Dim.Data, 1e9), "gb", "gigabyte", "gigabytes");
        Add(new(Dim.Data, 1e12), "tb", "terabyte", "terabytes");
        Add(new(Dim.Data, 1024), "kib", "kibibyte", "kibibytes");
        Add(new(Dim.Data, 1024d * 1024), "mib", "mebibyte", "mebibytes");
        Add(new(Dim.Data, 1024d * 1024 * 1024), "gib", "gibibyte", "gibibytes");
        Add(new(Dim.Data, 1024d * 1024 * 1024 * 1024), "tib", "tebibyte", "tebibytes");

        // Time (base: second)
        Add(new(Dim.Time, 0.001), "ms", "millisecond", "milliseconds");
        Add(new(Dim.Time, 1), "s", "sec", "secs", "second", "seconds");
        Add(new(Dim.Time, 60), "min", "mins", "minute", "minutes");
        Add(new(Dim.Time, 3600), "h", "hr", "hrs", "hour", "hours");
        Add(new(Dim.Time, 86400), "day", "days", "d");
        Add(new(Dim.Time, 604800), "week", "weeks", "wk", "wks");

        // Speed (base: metre per second)
        Add(new(Dim.Speed, 1000.0 / 3600), "km/h", "kph", "kmh");
        Add(new(Dim.Speed, 1609.344 / 3600), "mph");
        Add(new(Dim.Speed, 1), "m/s", "mps");

        return d;
    }

    /// <summary>Returns e.g. "5 km = 3.10686 mi"; false if the input is not a same-dimension conversion.</summary>
    public static bool TryConvert(string input, out string result)
    {
        result = "";
        if (string.IsNullOrWhiteSpace(input)) return false;
        var m = Query().Match(input);
        if (!m.Success) return false;
        if (!double.TryParse(m.Groups["n"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return false;

        var fromName = m.Groups["from"].Value;
        var toName = m.Groups["to"].Value;
        if (!Units.TryGetValue(fromName, out var from) || !Units.TryGetValue(toName, out var to)) return false;
        if (from.Dim != to.Dim) return false;

        var converted = (value * from.Factor + from.Offset - to.Offset) / to.Factor;
        if (double.IsNaN(converted) || double.IsInfinity(converted)) return false;

        result = $"{Format(value)} {fromName.ToLowerInvariant()} = {Format(converted)} {toName.ToLowerInvariant()}";
        return true;
    }

    /// <summary>Up to 6 significant digits, never in exponent notation, invariant culture.</summary>
    private static string Format(double v)
    {
        if (v == 0) return "0";
        int magnitude = (int)Math.Floor(Math.Log10(Math.Abs(v)));
        int decimals = 5 - magnitude;
        double rounded;
        if (decimals >= 0)
        {
            rounded = Math.Round(v, Math.Min(decimals, 15));
        }
        else
        {
            var scale = Math.Pow(10, -decimals);
            rounded = Math.Round(v / scale) * scale;
        }
        if (rounded == 0) return v.ToString("G6", CultureInfo.InvariantCulture);
        return rounded.ToString("0.###############", CultureInfo.InvariantCulture);
    }
}
