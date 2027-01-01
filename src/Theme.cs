using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ClaudeUsageTray;

internal sealed record Theme(Color Back, Color Text, Color Muted, Color Track, Color Accent, Color Warning, Color Critical, Color Unknown)
{
    public static readonly Theme Light = new(
        Color.FromArgb(249, 249, 249), Color.FromArgb(26, 26, 26), Color.FromArgb(92, 92, 92), Color.FromArgb(222, 222, 222),
        Color.FromArgb(32, 108, 205), Color.FromArgb(184, 104, 0), Color.FromArgb(190, 40, 40), Color.FromArgb(110, 110, 110));

    public static readonly Theme Dark = new(
        Color.FromArgb(48, 48, 48), Color.White, Color.FromArgb(178, 178, 178), Color.FromArgb(78, 78, 78),
        Color.FromArgb(44, 132, 246), Color.FromArgb(240, 165, 60), Color.FromArgb(240, 110, 110), Color.FromArgb(150, 150, 150));

    public static Theme Current => Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0 ? Dark : Light;

    /// <summary>Percentages where the color changes.</summary>
    public static readonly IReadOnlyList<double> Thresholds = [75, 90];

    /// <summary>Accent, except past a threshold or when the value is not current.</summary>
    public Color Level(double? percent, bool isStale) => percent is null || isStale ? Unknown
        : percent >= Thresholds[1] ? Critical
        : percent >= Thresholds[0] ? Warning
        : Accent;
}

/// <summary>What the icon shows: its number, its background, and the line that marks the weekly limit.</summary>
internal readonly record struct GlyphFace(string Text, Color Back, bool IsWeek = false);

internal static class TrayGlyph
{
    public static GlyphFace Face(double? percent, bool isStale, IconStyle style, bool isWeek = false)
    {
        // Same colors on light and dark taskbars.
        var level = Theme.Light.Level(percent, isStale);
        var back = level == Theme.Light.Accent ? style.Color : level == Theme.Light.Warning ? IconStyle.Warning : level;
        // Truncated, so 100 never shows before the limit is reached.
        var text = percent is null ? "?" : Math.Min(999, Math.Floor(percent.Value)).ToString("0");
        return new GlyphFace(text, back, isWeek);
    }

    public static Bitmap Draw(double? percent, bool isStale, int size, IconStyle style)
    {
        var face = Face(percent, isStale, style);
        return Draw(face, face, 1, size, style);
    }

    /// <summary>
    /// A frame between two faces, <paramref name="t"/> going from 0 to 1. The background fades, and each digit
    /// that changes rolls: up when the number rises, down when it falls. A number that gains or loses a digit rolls whole.
    /// </summary>
    public static Bitmap Draw(GlyphFace from, GlyphFace to, double t, int size, IconStyle style)
    {
        t = Math.Clamp(t, 0, 1);
        var back = Motion.Mix(from.Back, to.Back, t);
        var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var shape = Shapes.Rounded(new RectangleF(0, 0, size, size), size / 8f);
        using (var fill = new SolidBrush(back)) g.FillPath(fill, shape);
        g.SetClip(shape);

        using var ink = new SolidBrush(Motion.Mix(IconStyle.Ink(from.Back), IconStyle.Ink(to.Back), t));
        var line = (from.IsWeek ? 1 - t : 0) + (to.IsWeek ? t : 0);
        if (line > 0)
        {
            using var mark = new SolidBrush(Color.FromArgb((int)Math.Round(255 * line), ink.Color));
            g.FillRectangle(mark, WeekLine(size));
            // The digits make room for the line.
            g.TranslateTransform(0, (float)(-Math.Max(1, size / 16) * line));
        }
        var falls = int.TryParse(from.Text, out var a) && int.TryParse(to.Text, out var b) && b < a;
        // The old digit leaves by one side while the new one comes in from the other.
        var leave = (float)(t * size) * (falls ? 1 : -1);
        var enter = leave + (falls ? -size : size);
        var oldGlyphs = Glyphs(from.Text, style, size);
        var newGlyphs = Glyphs(to.Text, style, size);
        try
        {
            if (from.Text == to.Text || t >= 1) Fill(g, ink, newGlyphs, 0);
            else if (t <= 0) Fill(g, ink, oldGlyphs, 0);
            else if (from.Text.Length != to.Text.Length)
            {
                Fill(g, ink, oldGlyphs, leave);
                Fill(g, ink, newGlyphs, enter);
            }
            else
                for (var i = 0; i < to.Text.Length; i++)
                {
                    if (from.Text[i] == to.Text[i]) Fill(g, ink, [newGlyphs[i]], 0);
                    else
                    {
                        Fill(g, ink, [oldGlyphs[i]], leave);
                        Fill(g, ink, [newGlyphs[i]], enter);
                    }
                }
        }
        finally
        {
            foreach (var p in oldGlyphs.Concat(newGlyphs)) p.Dispose();
        }
        return bitmap;
    }

    /// <summary>Whole pixels, below the digits.</summary>
    internal static Rectangle WeekLine(int size)
    {
        int height = Math.Max(1, (int)Math.Round(size / 12d)), side = (int)Math.Round(size * 0.2);
        return new Rectangle(side, size - height - Math.Max(1, size / 16), size - 2 * side, height);
    }

    private static void Fill(Graphics g, Brush ink, IEnumerable<GraphicsPath> paths, float dy)
    {
        var state = g.Save();
        g.TranslateTransform(0, dy);
        foreach (var p in paths) g.FillPath(ink, p);
        g.Restore(state);
    }

    /// <summary>
    /// One path per character, fitted and centered in the icon. Digits share one width, so two numbers
    /// of the same length put their digits at the same places and an unchanged digit stays still.
    /// </summary>
    private static List<GraphicsPath> Glyphs(string text, IconStyle style, int size)
    {
        var (family, fontStyle) = Font(style);
        using var font = new Font(family, 100, fontStyle, GraphicsUnit.Pixel);
        using var measure = new Bitmap(1, 1);
        using var mg = Graphics.FromImage(measure);
        float Advance(char c) => mg.MeasureString(c.ToString(), font, PointF.Empty, StringFormat.GenericTypographic).Width;
        var digit = "0123456789".Max(Advance);

        var glyphs = new List<GraphicsPath>();
        float x = 0;
        foreach (var c in text)
        {
            var isDigit = char.IsAsciiDigit(c);
            var advance = Advance(c);
            var path = new GraphicsPath();
            path.AddString(c.ToString(), family, (int)fontStyle, 100, new PointF(x + (isDigit ? (digit - advance) / 2 : 0), 0), StringFormat.GenericTypographic);
            glyphs.Add(path);
            x += isDigit ? digit : advance;
        }

        // Height of the digits, so every number sits on the same line.
        using var reference = new GraphicsPath();
        reference.AddString("0123456789" + text, family, (int)fontStyle, 100, PointF.Empty, StringFormat.GenericTypographic);
        var r = reference.GetBounds();
        var scale = Math.Min(size * 0.94f / Math.Max(x, 1), size * 0.66f / Math.Max(r.Height, 1));
        using var m = new Matrix();
        m.Translate(size / 2f, size / 2f);
        m.Scale(scale, scale);
        m.Translate(-x / 2, -r.Y - r.Height / 2);
        foreach (var p in glyphs) p.Transform(m);
        family.Dispose();
        return glyphs;
    }

    /// <summary>The chosen font, or the Windows font when it is removed or has no digits.</summary>
    private static (FontFamily Family, FontStyle Style) Font(IconStyle style)
    {
        foreach (var name in new[] { style.Family, "Segoe UI" })
        {
            try
            {
                var family = new FontFamily(name);
                var available = new[] { style.Style, FontStyle.Regular, FontStyle.Bold, FontStyle.Italic, FontStyle.Bold | FontStyle.Italic }
                    .FirstOrDefault(family.IsStyleAvailable, (FontStyle)(-1));
                using var test = new GraphicsPath();
                if (available >= 0) test.AddString("0", family, (int)available, 100, PointF.Empty, StringFormat.GenericTypographic);
                if (available >= 0 && test.GetBounds().Height > 0) return (family, available);
                family.Dispose();
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                // Try the next font.
            }
        }
        return (new FontFamily(System.Drawing.Text.GenericFontFamilies.SansSerif), FontStyle.Regular);
    }

    public static Icon ToIcon(GlyphFace from, GlyphFace to, double t, int size, IconStyle style)
    {
        using var bitmap = Draw(from, to, t, size, style);
        var handle = bitmap.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);
}

internal static class Shapes
{
    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
