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

    /// <summary>Accent, except past a threshold or when the value is not current.</summary>
    public Color Level(double? percent, bool isStale) => percent is null || isStale ? Unknown
        : percent >= 90 ? Critical
        : percent >= 75 ? Warning
        : Accent;
}

internal static class TrayGlyph
{
    public static Bitmap Draw(double? percent, bool isStale, int size)
    {
        var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        // Same colors on light and dark taskbars: white text stays readable on all of them.
        using (var fill = new SolidBrush(Theme.Light.Level(percent, isStale)))
        using (var shape = Shapes.Rounded(new RectangleF(0, 0, size, size), size / 8f))
            g.FillPath(fill, shape);

        // Truncated, so 100 never shows before the limit is reached.
        var text = percent is null ? "?" : Math.Min(999, Math.Floor(percent.Value)).ToString("0");
        using var path = new GraphicsPath();
        using var family = new FontFamily(Fonts.Text);
        path.AddString(text, family, (int)FontStyle.Bold, 100, PointF.Empty, StringFormat.GenericTypographic);
        var b = path.GetBounds();
        var scale = Math.Min(size * 0.88f / b.Width, size * 0.66f / b.Height);
        using var m = new Matrix();
        m.Translate(size / 2f, size / 2f);
        m.Scale(scale, scale);
        m.Translate(-b.X - b.Width / 2, -b.Y - b.Height / 2);
        path.Transform(m);
        g.FillPath(Brushes.White, path);
        return bitmap;
    }

    public static Icon ToIcon(double? percent, bool isStale, int size)
    {
        using var bitmap = Draw(percent, isStale, size);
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
