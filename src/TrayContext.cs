using System.Diagnostics;
using Microsoft.Win32;

namespace ClaudeUsageTray;

internal sealed class TrayContext : ApplicationContext
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "claude-usage-tray";

    private static readonly TimeSpan UpdateEvery = TimeSpan.FromHours(6);
    private const int IconDuration = 350;
    private const int TurnDuration = 5_000;

    private readonly ClaudeCli _cli;
    private readonly Updater _updater;
    private readonly CancellationTokenSource _stop = new();
    private readonly AppSettings _settings;
    private readonly UsageState _state = new();
    private readonly ThresholdTracker _thresholds = new();
    private readonly UsagePanel _panel;
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu = new();
    private readonly ToolStripMenuItem _startup = new("Start with Windows");
    private readonly ToolStripMenuItem _interval = new("Refresh every");
    private readonly ToolStripMenuItem _zoom = new("Zoom");
    private readonly System.Windows.Forms.Timer _iconFrame = new() { Interval = 33 };
    private readonly ToolStripMenuItem _shows = new("Icon shows");
    private readonly System.Windows.Forms.Timer _turn = new() { Interval = TurnDuration };
    private bool _weekTurn;
    private GlyphFace? _face;
    private GlyphFace _faceFrom;
    private long _faceStart;
    private readonly ToolStripMenuItem _autoUpdate = new("Update automatically");
    private readonly System.Windows.Forms.Timer _updateTimer = new() { Interval = 60_000 };
    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly System.Windows.Forms.Timer _first = new() { Interval = 1 };
    private IconDialog? _dialog;
    private bool _isReading;
    private bool _isClosing;
    private bool _isUpdating;

    /// <summary>Set when an update replaced the executable: Program starts it after this context ends.</summary>
    public string? RestartPath { get; private set; }

    /// <param name="updated">True when an update just started this process.</param>
    public TrayContext(ClaudeCli cli, AppSettings settings, Updater updater, bool updated = false)
    {
        _cli = cli;
        _updater = updater;
        _settings = settings;
        _panel = new UsagePanel(_state, settings);
        BuildMenu();

        _tray = new NotifyIcon { ContextMenuStrip = _menu };
        _tray.MouseClick += async (_, e) => { if (e.Button == MouseButtons.Left) await TogglePanelAsync(); };
        // Keeps the time left current between two readings.
        _tray.MouseMove += (_, _) =>
        {
            var text = _state.Tooltip(DateTimeOffset.Now);
            if (text != _tray.Text) _tray.Text = text;
        };
        _settings.IconChanged += RestyleTray;
        _settings.ShowsChanged += RestartTurns;
        _turn.Tick += (_, _) =>
        {
            _weekTurn = !_weekTurn;
            UpdateTray();
        };
        _iconFrame.Tick += (_, _) => ShowIconFrame();
        RestartTurns();
        _tray.Visible = true;

        _timer.Tick += async (_, _) => await ReadAsync();
        _settings.IntervalChanged += RestartTimer;
        RestartTimer();
        // Starts the first reading once the message loop runs.
        _first.Tick += async (_, _) => { _first.Stop(); await ReadAsync(); };
        _first.Start();

        if (updated) _tray.ShowBalloonTip(8_000, "Claude usage", $"Updated to version {Updater.Current}.", ToolTipIcon.Info);
        // First check one minute after start, then every 6 hours.
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = (int)UpdateEvery.TotalMilliseconds;
            await UpdateAsync();
        };
        _updateTimer.Start();
    }

    private void BuildMenu()
    {
        _menu.Items.Add("Refresh", null, async (_, _) => await ReadAsync());
        foreach (var minutes in AppSettings.Intervals)
            _interval.DropDownItems.Add(new ToolStripMenuItem(minutes == 60 ? "1 hour" : minutes == 1 ? "1 minute" : $"{minutes} minutes",
                null, (_, _) => _settings.SetInterval(minutes)) { Tag = minutes });
        _menu.Items.Add(_interval);
        _menu.Items.Add("Open usage page", null, (_, _) => OpenUsagePage());
        _menu.Items.Add("Open log", null, (_, _) => OpenLog());
        _startup.Click += (_, _) => ToggleStartup();
        _menu.Items.Add(_startup);
        for (var z = AppSettings.MinZoom; z <= AppSettings.MaxZoom; z += AppSettings.ZoomStep)
        {
            var value = z;
            _zoom.DropDownItems.Add(new ToolStripMenuItem($"{value}%", null, (_, _) => _settings.SetZoom(value)) { Tag = value });
        }
        _menu.Items.Add(_zoom);
        foreach (var (shows, name) in new[] { (IconShows.Session, "5-hour limit"), (IconShows.Week, "Weekly limit"), (IconShows.Alternate, "Alternate") })
            _shows.DropDownItems.Add(new ToolStripMenuItem(name, null, (_, _) => _settings.SetShows(shows)) { Tag = shows });
        _menu.Items.Add(_shows);
        _menu.Items.Add("Customize icon...", null, (_, _) => CustomizeIcon());
        _autoUpdate.Click += (_, _) => _settings.SetAutoUpdate(!_settings.AutoUpdate);
        _menu.Items.Add(_autoUpdate);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Quit", null, (_, _) => Quit());
        _menu.Opening += (_, _) =>
        {
            _startup.Checked = IsStartup();
            _autoUpdate.Checked = _settings.AutoUpdate;
            foreach (ToolStripMenuItem item in _interval.DropDownItems) item.Checked = (int)item.Tag! == _settings.Interval;
            foreach (ToolStripMenuItem item in _shows.DropDownItems) item.Checked = (IconShows)item.Tag! == _settings.Shows;
            foreach (ToolStripMenuItem item in _zoom.DropDownItems) item.Checked = (int)item.Tag! == _settings.Zoom;
        };
    }

    private void RestartTimer()
    {
        _timer.Stop();
        _timer.Interval = _settings.Interval * 60_000;
        _timer.Start();
    }

    /// <summary>Shows the chosen limit at once. Alternating starts with the 5-hour limit.</summary>
    private void RestartTurns()
    {
        _turn.Stop();
        _weekTurn = false;
        if (_settings.Shows == IconShows.Alternate) _turn.Start();
        UpdateTray();
    }

    private async Task TogglePanelAsync()
    {
        // The click on the icon already closed the panel by taking its focus.
        if (_panel.Visible || DateTime.UtcNow - _panel.HiddenAt < TimeSpan.FromMilliseconds(300)) return;
        _panel.ShowNear(Cursor.Position);
        // Each click that opens the panel refreshes, unless a reading is running.
        await ReadAsync();
    }

    private async Task ReadAsync()
    {
        if (_isReading || _isClosing) return;
        _isReading = true;
        var clock = Stopwatch.StartNew();
        UsageReading reading;
        try
        {
            reading = await _cli.ReadAsync();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            reading = UsageReading.Failed(UsageStatus.CliError, DateTimeOffset.Now, e.Message);
        }
        _isReading = false;
        Log.Write(Describe(reading, clock.Elapsed));
        if (_isClosing) return;

        _state.Apply(reading);
        _panel.RefreshContent();
        UpdateTray();
        Notify(reading);
    }

    /// <summary>Percentages or the reason of the failure, never the raw output of Claude Code.</summary>
    internal static string Describe(UsageReading reading, TimeSpan took)
    {
        var seconds = took.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        var line = reading.Status == UsageStatus.Ok
            ? $"Reading in {seconds} s: {string.Join(", ", reading.Limits.Select(l => $"{l.LongLabel} {Format.Percent(l.Percent)}"))}."
            : $"Reading failed in {seconds} s: {reading.Message}";
        return reading.Via is null ? line : $"{line} [{reading.Via}]";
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

    /// <summary>A new font or color shows at once.</summary>
    private void RestyleTray() => UpdateTray(animate: false, force: true);

    private void UpdateTray(bool animate = true, bool force = false)
    {
        var now = DateTimeOffset.Now;
        var text = _state.Tooltip(now);
        if (text != _tray.Text) _tray.Text = text;
        var (percent, isWeek) = _state.IconValue(_settings.Shows, _weekTurn, now);
        var face = TrayGlyph.Face(percent, _state.IsStale, _settings.Icon, isWeek);
        if (face == _face && !force) return;

        // A change during a roll starts from the number it was rolling to.
        _faceFrom = animate && Motion.Enabled && _face is { } shown ? shown : face;
        _face = face;
        _faceStart = Motion.Now;
        ShowIconFrame();
        if (_faceFrom != face) _iconFrame.Start();
    }

    private void ShowIconFrame()
    {
        if (_face is not { } face) return;
        var t = Motion.Progress(_faceStart, Motion.Now, IconDuration);
        if (t >= 1) _iconFrame.Stop();
        var old = _tray.Icon;
        _tray.Icon = TrayGlyph.ToIcon(_faceFrom, face, Motion.Ease(t), SystemInformation.SmallIconSize.Width, _settings.Icon);
        old?.Dispose();
    }

    private void CustomizeIcon()
    {
        if (_dialog is not null)
        {
            _dialog.Activate();
            return;
        }
        using (_dialog = new IconDialog(_settings.Icon))
            if (_dialog.ShowDialog() == DialogResult.OK && !_isClosing) _settings.SetIcon(_dialog.Result);
        _dialog = null;
    }

    private static void OpenUsagePage()
    {
        using var p = Process.Start(new ProcessStartInfo("https://claude.ai/settings/usage") { UseShellExecute = true });
    }

    /// <summary>Installs a newer release, then ends this process so that Program starts the new one.</summary>
    private async Task UpdateAsync()
    {
        if (_isUpdating || _isClosing) return;
        if (!_settings.AutoUpdate)
        {
            Log.Write("Update check skipped: automatic updates are off.");
            return;
        }
        if (!Updater.CanInstall)
        {
            Log.Write("Update check skipped: this is not a published single-file build.");
            return;
        }
        _isUpdating = true;
        var exe = Environment.ProcessPath!;
        string? download = null;
        try
        {
            Updater.CleanUp(exe);
            var latest = await _updater.LatestAsync(_stop.Token);
            if (latest is null)
            {
                Log.Write($"Update check: version {Updater.Current}, the latest release has no executable to install.");
                return;
            }
            if (latest.Version <= Updater.Current)
            {
                Log.Write($"Update check: version {Updater.Current} is up to date (latest release {latest.Tag}).");
                return;
            }
            Log.Write($"Update check: {latest.Tag} is newer than {Updater.Current}, downloading.");
            download = await _updater.DownloadAsync(latest.Exe, Path.GetDirectoryName(exe)!, _stop.Token);
            Log.Write($"Downloaded {latest.Exe.Name}, size and SHA-256 match the release.");

            // Never restart in the middle of a reading or with the icon dialog open.
            for (var i = 0; i < 120 && _isReading; i++) await Task.Delay(500, _stop.Token);
            if (_isClosing || _isReading || _dialog is not null || !_settings.AutoUpdate)
            {
                Log.Write("Update postponed: a reading was running, the icon window was open or updates were turned off.");
                return;
            }

            Updater.Swap(exe, download);
            download = null;
            Log.Write($"Installed {latest.Tag}, restarting.");
            RestartPath = exe;
            Quit();
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException
            or InvalidDataException or OperationCanceledException)
        {
            // Offline, protected folder or bad download: keep this version and try again later.
            Log.Write($"Update failed, retrying in 6 hours: {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            if (download is not null) Updater.TryDelete(download);
            _isUpdating = false;
        }
    }

    private static void OpenLog()
    {
        if (Log.File is not { } file) return;
        if (!File.Exists(file)) Log.Write("Log opened.");
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            Log.Write($"Could not open the log: {e.Message}");
        }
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
        Log.Write(RestartPath is null ? "Quit." : "Quit to start the new version.");
        _isClosing = true;
        _timer.Stop();
        _updateTimer.Stop();
        _iconFrame.Stop();
        _turn.Stop();
        _stop.Cancel();
        _tray.Visible = false;
        _cli.Dispose();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _settings.IntervalChanged -= RestartTimer;
            _settings.IconChanged -= RestyleTray;
            _settings.ShowsChanged -= RestartTurns;
            _iconFrame.Dispose();
            _turn.Dispose();
            _timer.Dispose();
            _updateTimer.Dispose();
            _stop.Dispose();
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
