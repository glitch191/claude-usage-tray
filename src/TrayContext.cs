using System.Diagnostics;
using Microsoft.Win32;

namespace ClaudeUsageTray;

internal sealed class TrayContext : ApplicationContext
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "ClaudeUsageTray";
    private static readonly TimeSpan MinimumGap = TimeSpan.FromMinutes(1);

    private readonly ClaudeCli _cli;
    private readonly UsageState _state = new();
    private readonly ThresholdTracker _thresholds = new();
    private readonly UsagePanel _panel;
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 5 * 60 * 1000 };
    private readonly System.Windows.Forms.Timer _first = new() { Interval = 1 };
    private DateTimeOffset _lastStart = DateTimeOffset.MinValue;
    private bool _isReading;
    private bool _isClosing;

    public TrayContext(ClaudeCli cli)
    {
        _cli = cli;
        _panel = new UsagePanel(_state);

        var startup = new ToolStripMenuItem("Lancer au démarrage");
        startup.Click += (_, _) => ToggleStartup();
        _menu.Items.Add("Actualiser", null, async (_, _) => await ReadAsync());
        _menu.Items.Add("Ouvrir la page d'usage", null, (_, _) => OpenUsagePage());
        _menu.Items.Add(startup);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Quitter", null, (_, _) => Quit());
        _menu.Opening += (_, _) => startup.Checked = IsStartup();

        _tray = new NotifyIcon { ContextMenuStrip = _menu };
        _tray.MouseClick += async (_, e) => { if (e.Button == MouseButtons.Left) await TogglePanelAsync(); };
        UpdateTray();
        _tray.Visible = true;

        _timer.Tick += async (_, _) => await ReadAsync();
        _timer.Start();
        // Démarre la première lecture une fois la boucle de messages active.
        _first.Tick += async (_, _) => { _first.Stop(); await ReadAsync(); };
        _first.Start();
    }

    private async Task TogglePanelAsync()
    {
        // Le clic sur l'icône a déjà fermé le panneau en lui retirant le focus.
        if (_panel.Visible || DateTime.UtcNow - _panel.HiddenAt < TimeSpan.FromMilliseconds(300)) return;
        _panel.ShowNear(Cursor.Position);
        if (DateTimeOffset.Now - _lastStart >= MinimumGap) await ReadAsync();
    }

    private async Task ReadAsync()
    {
        if (_isReading || _isClosing) return;
        _isReading = true;
        _lastStart = DateTimeOffset.Now;
        _panel.IsReading = true;
        _panel.RefreshContent();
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
        _panel.IsReading = false;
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
            $"{n.Limit.LongLabel} : {Format.Percent(n.Limit.Percent)}. {Format.Reset(n.Limit, now)}"));
        _tray.ShowBalloonTip(10_000, "Usage Claude", text.Length > 250 ? text[..250] : text,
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
            _timer.Dispose();
            _first.Dispose();
            var icon = _tray.Icon;
            _tray.Dispose();
            icon?.Dispose();
            _menu.Dispose();
            _panel.Dispose();
        }
        base.Dispose(disposing);
    }
}
