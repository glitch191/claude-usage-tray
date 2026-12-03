using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ClaudeUsageTray;

internal sealed record Theme(Color Back, Color Text, Color Muted, Color Track)
{
    public static readonly Theme Light = new(Color.FromArgb(249, 249, 249), Color.FromArgb(26, 26, 26), Color.FromArgb(92, 92, 92), Color.FromArgb(222, 222, 222));
    public static readonly Theme Dark = new(Color.FromArgb(44, 44, 44), Color.White, Color.FromArgb(190, 190, 190), Color.FromArgb(78, 78, 78));

    public static bool IsDark => Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    public static Color Level(double? percent, bool isStale) => percent is null || isStale ? Color.FromArgb(110, 110, 110)
        : percent >= 90 ? Color.FromArgb(200, 40, 40)
        : percent >= 75 ? Color.FromArgb(240, 150, 30)
        : Color.FromArgb(30, 132, 73);
}

internal static class TrayGlyph
{
    public static Bitmap Draw(double? percent, bool isStale, int size)
    {
        var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var back = Theme.Level(percent, isStale);
        using (var fill = new SolidBrush(back))
        using (var shape = Shapes.Rounded(new RectangleF(0, 0, size, size), size / 5f))
            g.FillPath(fill, shape);

        // Tronqué, pour ne jamais annoncer 100 avant la limite.
        var text = percent is null ? "?" : Math.Min(999, Math.Floor(percent.Value)).ToString("0");
        using var path = new GraphicsPath();
        using var family = new FontFamily("Segoe UI");
        path.AddString(text, family, (int)FontStyle.Bold, 100, PointF.Empty, StringFormat.GenericTypographic);
        var b = path.GetBounds();
        var scale = Math.Min(size * 0.88f / b.Width, size * 0.66f / b.Height);
        using var m = new Matrix();
        m.Translate(size / 2f, size / 2f);
        m.Scale(scale, scale);
        m.Translate(-b.X - b.Width / 2, -b.Y - b.Height / 2);
        path.Transform(m);
        using var ink = new SolidBrush(back.R > 220 ? Color.Black : Color.White);
        g.FillPath(ink, path);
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
