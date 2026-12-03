using System.Diagnostics;
using Microsoft.Win32;

namespace ClaudeUsageTray;

internal sealed class TrayContext : ApplicationContext
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "claude-usage-tray";
    private static readonly TimeSpan MinimumGap = TimeSpan.FromMinutes(1);

    private readonly ClaudeCli _cli;
    private readonly AppSettings _settings;
    private readonly UsageState _state = new();
    private readonly ThresholdTracker _thresholds = new();
    private readonly UsagePanel _panel;
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu = new();
    private readonly ToolStripMenuItem _startup = new("Start with Windows");
    private readonly ToolStripMenuItem _interval = new("Refresh every");
    private readonly ToolStripMenuItem _zoom = new("Zoom");
    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly System.Windows.Forms.Timer _first = new() { Interval = 1 };
    private Font? _menuFont;
    private DateTimeOffset _lastStart = DateTimeOffset.MinValue;
    private bool _isReading;
    private bool _isClosing;

    public TrayContext(ClaudeCli cli, AppSettings settings)
    {
        _cli = cli;
        _settings = settings;
        _panel = new UsagePanel(_state, settings);
        BuildMenu();

        _tray = new NotifyIcon { ContextMenuStrip = _menu };
        _tray.MouseClick += async (_, e) => { if (e.Button == MouseButtons.Left) await TogglePanelAsync(); };
        UpdateTray();
        _tray.Visible = true;

        _timer.Tick += async (_, _) => await ReadAsync();
        _settings.IntervalChanged += RestartTimer;
        RestartTimer();
        // Starts the first reading once the message loop runs.
        _first.Tick += async (_, _) => { _first.Stop(); await ReadAsync(); };
        _first.Start();
    }

    private void BuildMenu()
    {
        _menu.Items.Add("Refresh", null, async (_, _) => await ReadAsync());
        foreach (var minutes in AppSettings.Intervals)
            _interval.DropDownItems.Add(new ToolStripMenuItem(minutes == 60 ? "1 hour" : minutes == 1 ? "1 minute" : $"{minutes} minutes",
                null, (_, _) => _settings.SetInterval(minutes)) { Tag = minutes });
        _menu.Items.Add(_interval);
        _menu.Items.Add("Open usage page", null, (_, _) => OpenUsagePage());
        _startup.Click += (_, _) => ToggleStartup();
        _menu.Items.Add(_startup);
        for (var z = AppSettings.MinZoom; z <= AppSettings.MaxZoom; z += AppSettings.ZoomStep)
        {
            var value = z;
            _zoom.DropDownItems.Add(new ToolStripMenuItem($"{value}%", null, (_, _) => _settings.SetZoom(value)) { Tag = value });
        }
        _menu.Items.Add(_zoom);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem($"Version {Application.ProductVersion}") { Enabled = false });
        _menu.Items.Add("Quit", null, (_, _) => Quit());
        _menu.Opening += (_, _) =>
        {
            _startup.Checked = IsStartup();
            foreach (ToolStripMenuItem item in _interval.DropDownItems) item.Checked = (int)item.Tag! == _settings.Interval;
            foreach (ToolStripMenuItem item in _zoom.DropDownItems) item.Checked = (int)item.Tag! == _settings.Zoom;
        };
        _settings.ZoomChanged += ScaleMenu;
        ScaleMenu();
    }

    private void RestartTimer()
    {
        _timer.Stop();
        _timer.Interval = _settings.Interval * 60_000;
        _timer.Start();
    }

    private void ScaleMenu()
    {
        var scale = _menu.DeviceDpi / 96f * _settings.Zoom / 100f;
        var old = _menuFont;
        _menuFont = new Font(Fonts.Text, 16 * scale, GraphicsUnit.Pixel);
        _menu.Font = _menuFont;
        _zoom.DropDown.Font = _menuFont;
        _interval.DropDown.Font = _menuFont;
        var padding = new Padding(0, (int)(5 * scale), 0, (int)(5 * scale));
        foreach (var item in _menu.Items.Cast<ToolStripItem>()
                     .Concat(_zoom.DropDownItems.Cast<ToolStripItem>()).Concat(_interval.DropDownItems.Cast<ToolStripItem>()))
            if (item is ToolStripMenuItem) item.Padding = padding;
        old?.Dispose();
    }

    private async Task TogglePanelAsync()
    {
        // The click on the icon already closed the panel by taking its focus.
        if (_panel.Visible || DateTime.UtcNow - _panel.HiddenAt < TimeSpan.FromMilliseconds(300)) return;
        _panel.ShowNear(Cursor.Position);
        if (DateTimeOffset.Now - _lastStart >= MinimumGap) await ReadAsync();
    }

    private async Task ReadAsync()
    {
        if (_isReading || _isClosing) return;
        _isReading = true;
        _lastStart = DateTimeOffset.Now;
        UsageReading reading;
        try
        {
            reading = await _cli.ReadAsync();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            reading = UsageReading.Failed(UsageStatus.CliError, DateTimeOffset.Now);
        }
        _isReading = false;
        if (_isClosing) return;

        _state.Apply(reading);
        _panel.RefreshContent();
        UpdateTray();
        Notify(reading);
    }

    private void Notify(UsageReading reading)
    {
        var notices = _thresholds.Check(reading);
        if (notices.Count == 0) return;
        var now = DateTimeOffset.Now;
        var text = string.Join("\n", notices.Select(n =>
            $"{n.Limit.LongLabel}: {Format.Percent(n.Limit.Percent)}. {Format.Reset(n.Limit, now)}"));
        _tray.ShowBalloonTip(10_000, "Claude usage", text.Length > 250 ? text[..250] : text,
            notices.Any(n => n.Threshold >= 90) ? ToolTipIcon.Warning : ToolTipIcon.Info);
    }

    private void UpdateTray()
    {
        var now = DateTimeOffset.Now;
        var old = _tray.Icon;
        _tray.Icon = TrayGlyph.ToIcon(_state.SessionPercent(now), _state.IsStale, SystemInformation.SmallIconSize.Width);
        old?.Dispose();
        _tray.Text = _state.Tooltip(now);
    }

    private static void OpenUsagePage()
    {
        using var p = Process.Start(new ProcessStartInfo("https://claude.ai/settings/usage") { UseShellExecute = true });
    }

    private static string StartupCommand => $"\"{Environment.ProcessPath}\"";

    private static bool IsStartup()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunName) is string s && s.Equals(StartupCommand, StringComparison.OrdinalIgnoreCase);
    }

    private static void ToggleStartup()
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (IsStartup()) key.DeleteValue(RunName, false);
        else key.SetValue(RunName, StartupCommand);
    }

    private void Quit()
    {
        _isClosing = true;
        _timer.Stop();
        _tray.Visible = false;
        _cli.Dispose();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _settings.ZoomChanged -= ScaleMenu;
            _settings.IntervalChanged -= RestartTimer;
            _timer.Dispose();
            _first.Dispose();
            var icon = _tray.Icon;
            _tray.Dispose();
            icon?.Dispose();
            _menu.Dispose();
            _menuFont?.Dispose();
            _panel.Dispose();
        }
        base.Dispose(disposing);
    }
}
