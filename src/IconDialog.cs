namespace ClaudeUsageTray;

/// <summary>Chooses the font, style and color of the tray icon, with a preview.</summary>
internal sealed class IconDialog : Form
{
    private static readonly (string Name, FontStyle Style)[] Styles =
    [
        ("Regular", FontStyle.Regular), ("Bold", FontStyle.Bold),
        ("Italic", FontStyle.Italic), ("Bold italic", FontStyle.Bold | FontStyle.Italic),
    ];

    private readonly ComboBox _font = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly ComboBox _style = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly Button _color = new() { Text = "Choose...", AutoSize = true, MinimumSize = new Size(0, 32) };
    private readonly Label _hex = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly PictureBox _preview = new() { Dock = DockStyle.Fill, MinimumSize = new Size(340, 80), SizeMode = PictureBoxSizeMode.CenterImage };
    private Color _chosen;
    private bool _isLoading;

    public IconDialog(IconStyle current)
    {
        Text = "Customize icon";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        _font.Items.AddRange([.. Fonts.Families]);
        _style.Items.AddRange([.. Styles.Select(s => s.Name)]);

        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddRow("Font", _font);
        AddRow("Style", _style);
        var colorRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        colorRow.Controls.AddRange([_color, _hex]);
        AddRow("Color", colorRow);
        Span(new Label { Text = "From 75%, the icon stays orange, then red from 90%. It is gray when the value is not current.", AutoSize = true, MaximumSize = new Size(340, 0), Margin = new Padding(3, 8, 3, 8) });
        Span(_preview);

        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 0) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(80, 32) };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true, MinimumSize = new Size(80, 32) };
        var reset = new Button { Text = "Restore defaults", AutoSize = true, MinimumSize = new Size(80, 32) };
        buttons.Controls.AddRange([cancel, ok, reset]);
        Span(buttons);
        Controls.Add(grid);
        AcceptButton = ok;
        CancelButton = cancel;

        _font.SelectedIndexChanged += (_, _) => UpdatePreview();
        _style.SelectedIndexChanged += (_, _) => UpdatePreview();
        _color.Click += (_, _) => ChooseColor();
        reset.Click += (_, _) => Apply(IconStyle.Default);
        Apply(current);

        void AddRow(string text, Control control)
        {
            grid.Controls.Add(new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 12, 8) });
            grid.Controls.Add(control);
        }

        void Span(Control control)
        {
            grid.Controls.Add(control);
            grid.SetColumnSpan(control, 2);
        }
    }

    public IconStyle Result => new(
        _font.SelectedItem as string ?? IconStyle.Default.Family,
        _style.SelectedIndex < 0 ? IconStyle.Default.Style : Styles[_style.SelectedIndex].Style,
        _chosen);

    private void Apply(IconStyle style)
    {
        _isLoading = true;
        var index = _font.FindStringExact(style.Family);
        _font.SelectedIndex = index >= 0 ? index : _font.FindStringExact(Fonts.Text);
        _style.SelectedIndex = Math.Max(0, Array.FindIndex(Styles, s => s.Style == style.Style));
        _chosen = style.Color;
        _isLoading = false;
        UpdatePreview();
    }

    private void ChooseColor()
    {
        using var dialog = new ColorDialog { Color = _chosen, FullOpen = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _chosen = Color.FromArgb(dialog.Color.R, dialog.Color.G, dialog.Color.B);
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        if (_isLoading) return;
        _hex.Text = IconStyle.ToHex(_chosen);
        var image = new Bitmap(330, 70);
        using (var g = Graphics.FromImage(image))
        {
            var x = 4;
            foreach (var (size, percent) in new[] { (16, 7), (16, 42), (24, 42), (32, 42), (64, 42), (32, 74) })
            {
                using var icon = TrayGlyph.Draw(percent, false, size, Result);
                g.DrawImageUnscaled(icon, x, (image.Height - size) / 2);
                x += size + 16;
            }
        }
        var old = _preview.Image;
        _preview.Image = image;
        old?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _preview.Image?.Dispose();
        base.Dispose(disposing);
    }
}
