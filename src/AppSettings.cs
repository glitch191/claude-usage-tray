using System.Text.Json;

namespace ClaudeUsageTray;

/// <summary>Interface zoom and refresh interval, kept between launches.</summary>
internal sealed class AppSettings
{
    public const int DefaultZoom = 125, MinZoom = 100, MaxZoom = 200, ZoomStep = 25;

    public const int DefaultInterval = 5;
    public static readonly IReadOnlyList<int> Intervals = [1, 2, 5, 10, 15, 30, 60];

    private readonly string? _file;

    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "claude-usage-tray");

    public int Zoom { get; private set; } = DefaultZoom;

    /// <summary>Minutes between two readings.</summary>
    public int Interval { get; private set; } = DefaultInterval;

    public event Action? ZoomChanged;
    public event Action? IntervalChanged;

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

    private static int? Number(JsonElement root, string name)
        => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var e)
            && e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var value) ? value : null;

    private void Save()
    {
        if (_file is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, JsonSerializer.Serialize(new { zoom = Zoom, intervalMinutes = Interval }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The setting still applies to this run.
        }
    }
}
