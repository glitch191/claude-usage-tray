using System.Text.Json;

namespace ClaudeUsageTray;

/// <summary>Interface zoom, kept between launches.</summary>
internal sealed class AppSettings
{
    public const int DefaultZoom = 125, MinZoom = 100, MaxZoom = 200, ZoomStep = 25;

    private readonly string? _file;

    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "claude-usage-tray");

    public int Zoom { get; private set; } = DefaultZoom;

    public event Action? ZoomChanged;

    /// <param name="file">Settings file, or null to keep settings in memory.</param>
    public AppSettings(string? file)
    {
        _file = file;
        if (file is null) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("zoom", out var zoom)
                && zoom.ValueKind == JsonValueKind.Number && zoom.TryGetInt32(out var value))
                Zoom = Math.Clamp(value, MinZoom, MaxZoom);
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

    private void Save()
    {
        if (_file is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, JsonSerializer.Serialize(new { zoom = Zoom }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The zoom still applies to this run.
        }
    }
}
