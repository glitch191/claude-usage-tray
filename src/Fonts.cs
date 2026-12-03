namespace ClaudeUsageTray;

/// <summary>Panel and icon fonts: those of the Claude apps when installed, else the Windows font.</summary>
internal static class Fonts
{
    /// <summary>Installed families, in alphabetical order.</summary>
    public static IReadOnlyList<string> Families { get; } = LoadInstalled();

    public static string Text { get; } = Pick("Anthropic Sans Text", "Segoe UI");
    public static string Panel { get; } = Pick("Anthropic Sans Display", "Segoe UI");
    public static string Label { get; } = Pick("Anthropic Sans Display Medium", "Segoe UI Semibold");

    internal static string Pick(string preferred, string fallback)
        => Families.Contains(preferred, StringComparer.OrdinalIgnoreCase) ? preferred : fallback;

    private static List<string> LoadInstalled()
    {
        using var fonts = new System.Drawing.Text.InstalledFontCollection();
        return fonts.Families.Select(f => f.Name).Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
