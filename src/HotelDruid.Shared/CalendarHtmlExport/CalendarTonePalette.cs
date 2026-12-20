using System.Globalization;

namespace HotelDruid.Shared.CalendarHtmlExport;

/// <summary>
/// Builds readable tonal shades around a Calendar state base color.
/// The first tone is the exact Calendar base color.
/// </summary>
public static class CalendarTonePalette
{
    private static readonly double[] LightnessOffsets = [0, 0.08, -0.08, 0.14, -0.14, 0.05, -0.05, 0.11, -0.11, 0.17, -0.17];

    public static CalendarTone Tone(CalendarExportState state, int index, string? avoidBackground = null)
    {
        var tones = Build(state, Math.Max(index + 1, 8));
        var chosen = tones[index % tones.Count];
        if (!string.IsNullOrWhiteSpace(avoidBackground)
            && string.Equals(chosen.Background, avoidBackground, StringComparison.OrdinalIgnoreCase))
        {
            chosen = tones[(index + 1) % tones.Count];
        }

        return chosen;
    }

    public static IReadOnlyList<CalendarTone> Build(CalendarExportState state, int count)
    {
        var needed = Math.Max(count, 1);
        var baseHex = CalendarStateColors.BaseColor(state);
        var (h, s, l) = HexToHsl(baseHex);
        var tones = new List<CalendarTone>(needed);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; tones.Count < needed && i < needed * 4; i++)
        {
            string hex;
            if (i == 0)
            {
                hex = NormalizeHex(baseHex);
            }
            else
            {
                var offset = LightnessOffsets[i % LightnessOffsets.Length];
                var cycle = i / LightnessOffsets.Length;
                var lightness = Clamp(l + offset - (cycle * 0.015), 0.42, 0.90);
                var saturation = Clamp(s + ((i % 2 == 0) ? 0.04 : -0.03), 0.35, 0.95);
                hex = HslToHex(h, saturation, lightness);
            }

            if (!seen.Add(hex) && i > 0)
            {
                hex = HslToHex(h, Clamp(s - 0.08, 0.30, 0.95), Clamp(l + ((i % 2 == 0) ? 0.18 : -0.18), 0.40, 0.92));
                seen.Add(hex);
            }

            tones.Add(new CalendarTone(hex, ReadableText(hex)));
        }

        return tones;
    }

    public static string ReadableText(string background)
    {
        var dark = ContrastRatio(background, CalendarStateColors.DarkText);
        var light = ContrastRatio(background, CalendarStateColors.LightText);
        return dark >= light ? CalendarStateColors.DarkText : CalendarStateColors.LightText;
    }

    public static double ContrastRatio(string first, string second)
    {
        var l1 = RelativeLuminance(first);
        var l2 = RelativeLuminance(second);
        var lighter = Math.Max(l1, l2);
        var darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    public static string NormalizeHex(string hex)
    {
        var value = hex.Trim();
        if (!value.StartsWith('#'))
        {
            value = "#" + value;
        }

        return value.ToLowerInvariant();
    }

    private static double RelativeLuminance(string hex)
    {
        var (r, g, b) = HexToRgb(hex);
        return 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
    }

    private static double Linear(int channel)
    {
        var value = channel / 255.0;
        return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }

    private static (int R, int G, int B) HexToRgb(string hex)
    {
        var value = NormalizeHex(hex)[1..];
        return (
            int.Parse(value[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            int.Parse(value[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            int.Parse(value[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }

    private static (double H, double S, double L) HexToHsl(string hex)
    {
        var (r8, g8, b8) = HexToRgb(hex);
        var r = r8 / 255.0;
        var g = g8 / 255.0;
        var b = b8 / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2.0;
        if (Math.Abs(max - min) < 0.00001)
        {
            return (0, 0, l);
        }

        var d = max - min;
        var s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        double h;
        if (Math.Abs(max - r) < 0.00001)
        {
            h = (g - b) / d + (g < b ? 6 : 0);
        }
        else if (Math.Abs(max - g) < 0.00001)
        {
            h = (b - r) / d + 2;
        }
        else
        {
            h = (r - g) / d + 4;
        }

        return (h / 6.0, s, l);
    }

    private static string HslToHex(double h, double s, double l)
    {
        double r, g, b;
        if (s <= 0)
        {
            r = g = b = l;
        }
        else
        {
            var q = l < 0.5 ? l * (1 + s) : l + s - l * s;
            var p = 2 * l - q;
            r = HueToRgb(p, q, h + 1.0 / 3.0);
            g = HueToRgb(p, q, h);
            b = HueToRgb(p, q, h - 1.0 / 3.0);
        }

        return $"#{ToByte(r):x2}{ToByte(g):x2}{ToByte(b):x2}";
    }

    private static double HueToRgb(double p, double q, double t)
    {
        if (t < 0) t += 1;
        if (t > 1) t -= 1;
        if (t < 1.0 / 6.0) return p + (q - p) * 6 * t;
        if (t < 1.0 / 2.0) return q;
        if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6;
        return p;
    }

    private static int ToByte(double value)
        => (int)Math.Round(Clamp(value, 0, 1) * 255);

    private static double Clamp(double value, double min, double max)
        => Math.Min(max, Math.Max(min, value));
}

public sealed record CalendarTone(string Background, string Color);
