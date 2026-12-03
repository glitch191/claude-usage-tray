using System.Globalization;

namespace ClaudeUsageTray;

/// <summary>Font of the icon digits, and icon color below the first threshold.</summary>
internal sealed record IconStyle(string Family, FontStyle Style, Color Color)
{
    /// <summary>Yellow rather than orange, to stand out from the default color.</summary>
    public static readonly Color Warning = Color.FromArgb(245, 197, 24);

    /// <summary>The Claude color.</summary>
    public static IconStyle Default { get; } = new(Fonts.Text, FontStyle.Bold, Color.FromArgb(217, 119, 87));

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static Color? FromHex(string? text)
        => text is { Length: 7 } && text[0] == '#'
            && int.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb)
            ? Color.FromArgb(255, Color.FromArgb(rgb)) : null;

    /// <summary>White while it is readable (contrast of at least 3), else black.</summary>
    public static Color Ink(Color back)
    {
        static double Linear(byte v)
        {
            var s = v / 255d;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        var luminance = 0.2126 * Linear(back.R) + 0.7152 * Linear(back.G) + 0.0722 * Linear(back.B);
        return 1.05 / (luminance + 0.05) >= 3 ? Color.White : Color.Black;
    }
}
