using System.Text.Json;

namespace ClaudeUsageTray;

/// <summary>Limit shown in the icon.</summary>
internal enum IconShows { Session, Week, Alternate }

/// <summary>Panel zoom, refresh interval, icon look and updates, kept between launches.</summary>
internal sealed class AppSettings
{
    public const int DefaultZoom = 125, MinZoom = 50, MaxZoom = 200, ZoomStep = 25;

    public const int DefaultInterval = 5;
    public static readonly IReadOnlyList<int> Intervals = [1, 2, 5, 10, 15, 30, 60];

    private readonly string? _file;

    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "claude-usage-tray");

    public int Zoom { get; private set; } = DefaultZoom;

    /// <summary>Minutes between two readings.</summary>
    public int Interval { get; private set; } = DefaultInterval;

    public IconStyle Icon { get; private set; } = IconStyle.Default;

    public IconShows Shows { get; private set; } = IconShows.Session;

    /// <summary>Installs newer GitHub releases by itself. On by default.</summary>
    public bool AutoUpdate { get; private set; } = true;

    public event Action? ZoomChanged;
    public event Action? IntervalChanged;
    public event Action? IconChanged;
    public event Action? ShowsChanged;

    /// <param name="file">Settings file, or null to keep settings in memory.</param>
    public AppSettings(string? file)
    {
        _file = file;
        if (file is null) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (Number(doc.RootElement, "zoom") is { } zoom) Zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
            if (Number(doc.RootElement, "intervalMinutes") is { } minutes && Intervals.Contains(minutes)) Interval = minutes;
            foreach (var shows in Enum.GetValues<IconShows>())
                if (Word(doc.RootElement, "iconShows") == shows.ToString().ToLowerInvariant()) Shows = shows;
            var style = Number(doc.RootElement, "iconStyle") is { } n && n is >= 0 and <= 3 ? (FontStyle)n : Icon.Style;
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("autoUpdate", out var auto)
                && auto.ValueKind is JsonValueKind.True or JsonValueKind.False) AutoUpdate = auto.GetBoolean();
            Icon = new IconStyle(Word(doc.RootElement, "iconFont") ?? Icon.Family, style,
                IconStyle.FromHex(Word(doc.RootElement, "iconColor")) ?? Icon.Color);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // Missing or unreadable settings: keep the defaults.
        }
    }

    public void SetZoom(int value)
    {
        value = Math.Clamp(value, MinZoom, MaxZoom);
        if (value == Zoom) return;
        Zoom = value;
        Save();
        ZoomChanged?.Invoke();
    }

    public void SetInterval(int minutes)
    {
        if (minutes == Interval || !Intervals.Contains(minutes)) return;
        Interval = minutes;
        Save();
        IntervalChanged?.Invoke();
    }

    public void SetIcon(IconStyle icon)
    {
        if (icon == Icon) return;
        Icon = icon;
        Save();
        IconChanged?.Invoke();
    }

    public void SetShows(IconShows shows)
    {
        if (shows == Shows) return;
        Shows = shows;
        Save();
        ShowsChanged?.Invoke();
    }

    public void SetAutoUpdate(bool value)
    {
        if (value == AutoUpdate) return;
        AutoUpdate = value;
        Save();
    }

    private static string? Word(JsonElement root, string name)
        => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var e)
            && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    private static int? Number(JsonElement root, string name)
        => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var e)
            && e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var value) ? value : null;

    private void Save()
    {
        if (_file is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, JsonSerializer.Serialize(new
            {
                zoom = Zoom,
                intervalMinutes = Interval,
                iconFont = Icon.Family == IconStyle.Default.Family ? null : Icon.Family,
                iconStyle = (int)Icon.Style,
                iconColor = Icon.Color == IconStyle.Default.Color ? null : IconStyle.ToHex(Icon.Color),
                iconShows = Shows.ToString().ToLowerInvariant(),
                autoUpdate = AutoUpdate,
            }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The setting still applies to this run.
        }
    }
}
