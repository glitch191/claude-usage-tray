using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace ClaudeUsageTray;

internal sealed class UsagePanel : Form
{
    private const int LogicalWidth = 400;
    private readonly UsageState _state;
    private readonly AppSettings _settings;
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 15_000 };
    private readonly System.Windows.Forms.Timer _frame = new() { Interval = 15 };
    private readonly BarMotion _bars = new(250);

    /// <summary>Animation clock, replaced in tests.</summary>
    internal Func<long> Clock = () => Motion.Now;

    public DateTime HiddenAt { get; private set; }

    public UsagePanel(UsageState state, AppSettings settings)
    {
        _state = state;
        _settings = settings;
        Text = "claude-usage-tray";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        DoubleBuffered = true;
        _tick.Tick += (_, _) => Invalidate();
        _frame.Tick += (_, _) =>
        {
            Invalidate();
            if (!_bars.IsRunning(Clock())) _frame.Stop();
        };
        _settings.ZoomChanged += RefreshContent;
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
        // A change made while the panel is hidden shows at once.
        Retarget(Visible && Motion.Enabled);
        if (!Visible) return;
        Fit(Screen.FromControl(this).WorkingArea);
        Invalidate();
        if (_bars.IsRunning(Clock())) _frame.Start();
    }

    /// <summary>Points each bar at the latest reading.</summary>
    internal void Retarget(bool animate)
    {
        var now = Clock();
        foreach (var limit in _state.LastGood?.Limits ?? [])
            _bars.Set(limit.Source, limit.Percent, now, animate);
    }

    private void Fit(Rectangle area)
    {
        using var g = CreateGraphics();
        Bounds = Place(area, Measure(g, DateTimeOffset.Now), S(12));
        int smallCorners = 3;
        _ = DwmSetWindowAttribute(Handle, 33, ref smallCorners, sizeof(int));
    }

    /// <summary>Bottom right of the work area, never outside it.</summary>
    internal static Rectangle Place(Rectangle area, Size size, int margin)
    {
        var width = Math.Min(size.Width, area.Width);
        var height = Math.Min(size.Height, area.Height);
        return new Rectangle(
            Math.Max(area.Left, area.Right - width - margin),
            Math.Max(area.Top, area.Bottom - height - margin), width, height);
    }

    private void Dismiss()
    {
        _tick.Stop();
        _frame.Stop();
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
        if (!e.Control) return;
        switch (e.KeyCode)
        {
            case Keys.Oemplus or Keys.Add: _settings.SetZoom(_settings.Zoom + AppSettings.ZoomStep); break;
            case Keys.OemMinus or Keys.Subtract: _settings.SetZoom(_settings.Zoom - AppSettings.ZoomStep); break;
            case Keys.D0 or Keys.NumPad0: _settings.SetZoom(AppSettings.DefaultZoom); break;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (ModifierKeys.HasFlag(Keys.Control) && e.Delta != 0)
            _settings.SetZoom(_settings.Zoom + Math.Sign(e.Delta) * AppSettings.ZoomStep);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Alt+F4 hides the panel and keeps the app running.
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

    private int S(float v) => (int)Math.Round(v * DeviceDpi / 96f * _settings.Zoom / 100f);

    internal Size Measure(Graphics g, DateTimeOffset now) => new(S(LogicalWidth), Render(g, now, false));

    /// <summary>Draws the content, or only measures it, and returns its height.</summary>
    internal int Render(Graphics g, DateTimeOffset now, bool paint, Theme? forced = null)
    {
        var theme = forced ?? Theme.Current;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // No pixel fitting: it distorts the spacing of the Claude fonts.
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        if (paint) g.Clear(theme.Back);
        using var label = new Font(Fonts.Label, S(15), GraphicsUnit.Pixel);
        using var body = new Font(Fonts.Panel, S(15), GraphicsUnit.Pixel);
        using var small = new Font(Fonts.Panel, S(13), GraphicsUnit.Pixel);
        int pad = S(16), w = S(LogicalWidth) - 2 * pad, y = pad;
        int Line(string s, Font f, Color c, int width)
        {
            var h = (int)Math.Ceiling(g.MeasureString(s, f, width, StringFormat.GenericTypographic).Height);
            using var ink = new SolidBrush(c);
            if (paint) g.DrawString(s, f, ink, new RectangleF(pad, y, width, h + 1), StringFormat.GenericTypographic);
            return h;
        }

        // Same rows as the Claude Code usage card: label, then reset time and percentage, then a thin bar.
        var limits = _state.LastGood?.Limits ?? [];
        var clock = Clock();
        for (var i = 0; i < limits.Count; i++)
        {
            var limit = limits[i];
            var isOver = limit.ResetsAt <= now;
            if (i > 0) y += S(14);

            // While a bar glides, its percentage counts in whole numbers.
            var bar = _bars.State(limit.Source, limit.Percent, clock);
            var percent = isOver ? "n/a" : Format.Percent(bar.T < 1 ? Math.Round(bar.Value) : limit.Percent);
            var reset = Format.Reset(limit, now);
            var details = reset.Length > 0 ? $"{reset}   {percent}" : percent;
            var width = Tabular(g, details, body, null, 0, 0);
            using (var muted = new SolidBrush(theme.Muted))
                if (paint) Tabular(g, details, body, muted, pad + w - width, y);
            y += Math.Max(body.Height, Line(limit.LongLabel, label, theme.Text, Math.Max(S(80), w - (int)Math.Ceiling(width) - S(12)))) + S(6);

            if (paint)
            {
                var box = new RectangleF(pad, y, w, S(4));
                using var track = new SolidBrush(theme.Track);
                using var trackShape = Shapes.Rounded(box, S(2));
                g.FillPath(track, trackShape);
                var part = isOver ? 0 : (float)Math.Clamp(bar.Value / 100, 0, 1);
                if (part > 0)
                {
                    using var fill = new SolidBrush(BarColor(theme, _state.IsStale, bar.Value, bar.From, bar.To));
                    using var fillShape = Shapes.Rounded(box with { Width = Math.Max(S(4), w * part) }, S(2));
                    g.FillPath(fill, fillShape);
                }
            }
            y += S(4);
        }

        // Nothing under the bars unless there is something to report.
        var notice = _state.IsStale
            ? _state.LastGood is { } good ? $"{_state.Last!.Message} Last read: {Format.Time(good.At)}." : _state.Last!.Message
            : limits.Count == 0 ? "Reading usage..." : "";
        if (notice.Length > 0)
        {
            if (limits.Count > 0) y += S(12);
            y += Line(notice, small, theme.Text, w);
        }
        return y + pad;
    }

    /// <summary>
    /// The color of a gliding bar: it keeps its color until it crosses a threshold,
    /// then fades to the new one by the time it stops.
    /// </summary>
    internal static Color BarColor(Theme theme, bool isStale, double value, double from, double to)
    {
        var start = theme.Level(from, isStale);
        var end = theme.Level(to, isStale);
        if (start == end || value == to) return end;
        var edge = to > from ? Theme.Thresholds.First(x => x > from) : Theme.Thresholds.Last(x => x <= from);
        return Motion.Mix(start, end, to == edge ? 1 : (value - edge) / (to - edge));
    }

    /// <summary>Draws text with digits of equal width, or only measures it when brush is null.</summary>
    private static float Tabular(Graphics g, string text, Font font, Brush? brush, float x, float y)
    {
        using var format = new StringFormat(StringFormat.GenericTypographic);
        format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
        float Width(string s) => g.MeasureString(s, font, PointF.Empty, format).Width;
        var digit = Enumerable.Range(0, 10).Max(d => Width(d.ToString()));
        var start = x;
        for (var i = 0; i < text.Length;)
        {
            var end = i + 1;
            var isDigit = char.IsAsciiDigit(text[i]);
            while (!isDigit && end < text.Length && !char.IsAsciiDigit(text[end])) end++;
            var part = text[i..end];
            var natural = Width(part);
            if (brush is not null) g.DrawString(part, font, brush, x + (isDigit ? (digit - natural) / 2 : 0), y, format);
            x += isDigit ? digit : natural;
            i = end;
        }
        return x - start;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _settings.ZoomChanged -= RefreshContent;
            _tick.Dispose();
            _frame.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
