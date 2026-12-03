using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace ClaudeUsageTray;

internal sealed class UsagePanel : Form
{
    private const int LogicalWidth = 340;
    private readonly UsageState _state;
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 15_000 };

    public DateTime HiddenAt { get; private set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsReading { get; set; }

    public UsagePanel(UsageState state)
    {
        _state = state;
        Text = "Usage Claude";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        DoubleBuffered = true;
        _tick.Tick += (_, _) => Invalidate();
    }

    public void ShowNear(Point anchor)
    {
        var area = Screen.FromPoint(anchor).WorkingArea;
        Location = area.Location;
        _ = Handle;
        Fit(area);
        Show();
        Activate();
        Invalidate();
        _tick.Start();
    }

    public void RefreshContent()
    {
        if (!Visible) return;
        Fit(Screen.FromControl(this).WorkingArea);
        Invalidate();
    }

    private void Fit(Rectangle area)
    {
        using var g = CreateGraphics();
        var size = new Size(S(LogicalWidth), Render(g, DateTimeOffset.Now, false));
        Bounds = new Rectangle(area.Right - size.Width - S(12), area.Bottom - size.Height - S(12), size.Width, size.Height);
        int round = 2;
        _ = DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
    }

    private void Dismiss()
    {
        _tick.Stop();
        HiddenAt = DateTime.UtcNow;
        Hide();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (Visible) Dismiss();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) Dismiss();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Alt+F4 masque le panneau, l'app reste active.
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Dismiss();
        }
        base.OnFormClosing(e);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        RefreshContent();
    }

    protected override void OnPaint(PaintEventArgs e) => Render(e.Graphics, DateTimeOffset.Now, true);

    private int S(float v) => (int)Math.Round(v * DeviceDpi / 96f);

    /// <summary>Dessine le contenu (ou le mesure seulement) et retourne sa hauteur.</summary>
    internal int Render(Graphics g, DateTimeOffset now, bool paint, Theme? forced = null)
    {
        var theme = forced ?? (Theme.IsDark ? Theme.Dark : Theme.Light);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (paint) g.Clear(theme.Back);
        using var title = new Font("Segoe UI Semibold", S(16), GraphicsUnit.Pixel);
        using var body = new Font("Segoe UI", S(14), GraphicsUnit.Pixel);
        using var small = new Font("Segoe UI", S(12), GraphicsUnit.Pixel);
        int pad = S(18), w = S(LogicalWidth) - 2 * pad, y = pad;
        const TextFormatFlags wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

        int Line(string s, Font f, Color c, TextFormatFlags extra = 0)
        {
            var h = TextRenderer.MeasureText(g, s, f, new Size(w, int.MaxValue), wrap).Height;
            if (paint) TextRenderer.DrawText(g, s, f, new Rectangle(pad, y, w, h), c, wrap | extra);
            return h;
        }

        y += Line("Usage Claude", title, theme.Text) + S(12);

        foreach (var limit in _state.LastGood?.Limits ?? [])
        {
            var isOver = limit.ResetsAt <= now;
            Line(isOver ? "?" : Format.Percent(limit.Percent), body, theme.Text, TextFormatFlags.Right);
            y += Line(limit.LongLabel, body, theme.Text) + S(6);
            if (paint)
            {
                var bar = new RectangleF(pad, y, w, S(8));
                using var track = new SolidBrush(theme.Track);
                using var trackShape = Shapes.Rounded(bar, S(4));
                g.FillPath(track, trackShape);
                var part = isOver ? 0 : (float)Math.Clamp(limit.Percent / 100, 0, 1);
                if (part > 0)
                {
                    using var fill = new SolidBrush(Theme.Level(limit.Percent, _state.IsStale));
                    using var fillShape = Shapes.Rounded(bar with { Width = Math.Max(S(8), w * part) }, S(4));
                    g.FillPath(fill, fillShape);
                }
            }
            y += S(8) + S(5);
            var reset = Format.Reset(limit, now);
            if (reset.Length > 0) y += Line(reset, small, theme.Muted);
            y += S(14);
        }

        if (_state.IsStale) y += Line(_state.Last!.Message, small, theme.Text) + S(8);
        var footer = IsReading ? "Lecture en cours…"
            : _state.LastGood is { } good ? $"Dernière lecture : {Format.Time(good.At)}" : "Aucune lecture réussie";
        y += Line(footer, small, theme.Muted);
        return y + pad;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tick.Dispose();
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
