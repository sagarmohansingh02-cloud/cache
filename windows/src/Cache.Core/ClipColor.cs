using System.Globalization;

namespace Cache.Core;

/// <summary>
/// Turns a colour clip's text into a colour, and back into every notation a
/// designer might want to paste. Channels run 0–1.
/// </summary>
public readonly record struct ClipColor(double R, double G, double B, double A = 1)
{
    public readonly record struct Notation(string Label, string Value);

    public byte R8 => Byte(R);
    public byte G8 => Byte(G);
    public byte B8 => Byte(B);
    public byte A8 => Byte(A);

    private static byte Byte(double channel) => (byte)Math.Round(Math.Clamp(channel, 0, 1) * 255, MidpointRounding.AwayFromZero);

    public static ClipColor? Parse(string? text)
    {
        var raw = text?.Trim();
        if (string.IsNullOrEmpty(raw)) return null;
        if (raw.StartsWith("rgb", StringComparison.OrdinalIgnoreCase)) return FromRgb(raw);
        if (raw.StartsWith("hsl", StringComparison.OrdinalIgnoreCase)) return FromHsl(raw);
        return FromHex(raw);
    }

    /// <summary>True for colours light enough that white text on them would vanish. WCAG weighting.</summary>
    public bool IsLight
    {
        get
        {
            static double Channel(double c) => c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            return (0.2126 * Channel(R)) + (0.7152 * Channel(G)) + (0.0722 * Channel(B)) > 0.45;
        }
    }

    public IReadOnlyList<Notation> Notations()
    {
        var hex = $"#{R8:X2}{G8:X2}{B8:X2}";
        var rgb = $"rgb({R8}, {G8}, {B8})";

        double max = Math.Max(R, Math.Max(G, B)), min = Math.Min(R, Math.Min(G, B));
        double lightness = (max + min) / 2, delta = max - min, hue = 0, saturation = 0;
        if (delta > 0)
        {
            saturation = delta / (1 - Math.Abs((2 * lightness) - 1));
            if (max == R) hue = ((G - B) / delta) % 6;
            else if (max == G) hue = ((B - R) / delta) + 2;
            else hue = ((R - G) / delta) + 4;
            hue *= 60;
            if (hue < 0) hue += 360;
        }
        var hsl = $"hsl({Whole(hue)}, {Whole(saturation * 100)}%, {Whole(lightness * 100)}%)";

        var k = 1 - max;
        var cmyk = k >= 1
            ? "cmyk(0%, 0%, 0%, 100%)"
            : $"cmyk({Whole((1 - R - k) / (1 - k) * 100)}%, {Whole((1 - G - k) / (1 - k) * 100)}%, {Whole((1 - B - k) / (1 - k) * 100)}%, {Whole(k * 100)}%)";

        return [new("HEX", hex), new("RGB", rgb), new("HSL", hsl), new("CMYK", cmyk)];
    }

    private static int Whole(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);

    // MARK: - Parsing

    private static ClipColor? FromHex(string text)
    {
        var hex = text.StartsWith('#') ? text[1..] : text;
        if (hex.Length is 3 or 4) hex = string.Concat(hex.Select(c => new string(c, 2)));
        if (hex.Length is not (6 or 8)) return null;
        if (!uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)) return null;

        var hasAlpha = hex.Length == 8;
        double Channel(int shift) => ((value >> shift) & 0xFF) / 255.0;
        return hasAlpha
            ? new ClipColor(Channel(24), Channel(16), Channel(8), Channel(0))
            : new ClipColor(Channel(16), Channel(8), Channel(0));
    }

    private static string[] Components(string text)
    {
        int open = text.IndexOf('('), close = text.LastIndexOf(')');
        return open < 0 || close <= open
            ? []
            : text[(open + 1)..close].Split([',', ' ', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static double? Number(string token, double percentScale)
    {
        var isPercent = token.EndsWith('%');
        if (!double.TryParse(isPercent ? token[..^1] : token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return null;
        return isPercent ? value / 100 * percentScale : value;
    }

    private static ClipColor? FromRgb(string text)
    {
        var parts = Components(text);
        if (parts.Length < 3) return null;
        double? r = Number(parts[0], 255), g = Number(parts[1], 255), b = Number(parts[2], 255);
        if (r is null || g is null || b is null) return null;
        var a = parts.Length > 3 ? Number(parts[3], 1) ?? 1 : 1;
        return new ClipColor(r.Value / 255, g.Value / 255, b.Value / 255, a);
    }

    private static ClipColor? FromHsl(string text)
    {
        var parts = Components(text);
        if (parts.Length < 3) return null;
        double? h = Number(parts[0].Replace("deg", string.Empty, StringComparison.OrdinalIgnoreCase), 360), s = Number(parts[1], 1), l = Number(parts[2], 1);
        if (h is null || s is null || l is null) return null;
        var a = parts.Length > 3 ? Number(parts[3], 1) ?? 1 : 1;

        var chroma = (1 - Math.Abs((2 * l.Value) - 1)) * s.Value;
        var prime = ((h.Value % 360) + 360) % 360 / 60;
        var x = chroma * (1 - Math.Abs((prime % 2) - 1));
        var (r1, g1, b1) = prime switch
        {
            < 1 => (chroma, x, 0.0),
            < 2 => (x, chroma, 0.0),
            < 3 => (0.0, chroma, x),
            < 4 => (0.0, x, chroma),
            < 5 => (x, 0.0, chroma),
            _ => (chroma, 0.0, x),
        };
        var m = l.Value - (chroma / 2);
        return new ClipColor(r1 + m, g1 + m, b1 + m, a);
    }
}
