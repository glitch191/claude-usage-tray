namespace ClaudeUsageTray;

/// <summary>Panel and icon fonts: those of the Claude apps when installed, else the Windows font.</summary>
internal static class Fonts
{
    private static readonly HashSet<string> Installed = LoadInstalled();

    public static string Text { get; } = Pick("Anthropic Sans Text", "Segoe UI");
    public static string Label { get; } = Pick("Anthropic Sans Text Medium", "Segoe UI Semibold");

    internal static string Pick(string preferred, string fallback)
        => Installed.Contains(preferred) ? preferred : fallback;

    private static HashSet<string> LoadInstalled()
    {
        using var fonts = new System.Drawing.Text.InstalledFontCollection();
        return fonts.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}
