using System.Globalization;

namespace ClaudeUsageTray;

/// <summary>Dernière lecture réussie et dernière erreur, sans interface.</summary>
internal sealed class UsageState
{
    public UsageReading? LastGood { get; private set; }
    public UsageReading? Last { get; private set; }

    public bool IsStale => Last is not null && Last.Status != UsageStatus.Ok;

    public void Apply(UsageReading reading)
    {
        Last = reading;
        if (reading.Status == UsageStatus.Ok) LastGood = reading;
    }

    /// <summary>Pourcentage de 5 h, ou null s'il est inconnu ou périmé.</summary>
    public double? SessionPercent(DateTimeOffset now)
        => LastGood?.Session is { } s && !(s.ResetsAt <= now) ? s.Percent : null;

    public string Tooltip(DateTimeOffset now)
    {
        if (Last is null) return "Claude : lecture en cours…";
        if (LastGood is null) return Cut(Last.Message);
        var text = string.Join(" · ", LastGood.Limits.Select(l =>
            $"{l.ShortLabel} : {(l.ResetsAt <= now ? "?" : Format.Percent(l.Percent))}"));
        return Cut(IsStale ? $"{text} (lu à {Format.Time(LastGood.At)})" : text);
    }

    private static string Cut(string s) => s.Length <= 127 ? s : s[..126] + "…";
}

/// <summary>Un avis par seuil et par période, pour chaque limite.</summary>
internal sealed class ThresholdTracker
{
    private readonly Dictionary<string, (DateTimeOffset? Reset, int Level)> _seen = [];

    public IReadOnlyList<(UsageLimit Limit, int Threshold)> Check(UsageReading reading)
    {
        var notices = new List<(UsageLimit, int)>();
        if (reading.Status != UsageStatus.Ok) return notices;
        foreach (var limit in reading.Limits)
        {
            var level = limit.Percent >= 90 ? 90 : limit.Percent >= 75 ? 75 : 0;
            var before = _seen.TryGetValue(limit.Source, out var s) && SamePeriod(s.Reset, limit.ResetsAt) ? s.Level : 0;
            if (level > before) notices.Add((limit, level));
            _seen[limit.Source] = (limit.ResetsAt, Math.Max(level, before));
        }
        return notices;
    }

    private static bool SamePeriod(DateTimeOffset? a, DateTimeOffset? b)
        => a is null || b is null ? a is null && b is null : (a.Value - b.Value).Duration() < TimeSpan.FromMinutes(30);
}

internal static class Format
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-CA");

    public static string Percent(double p) => p.ToString("0.#", Fr) + " %";

    public static string Time(DateTimeOffset t) => t.ToLocalTime().ToString("H' h 'mm", Fr);

    public static string Reset(UsageLimit limit, DateTimeOffset now)
    {
        if (limit.ResetsAt is not { } at) return limit.ResetText is null ? "" : $"Réinitialisation : {limit.ResetText}";
        var left = at - now;
        if (left <= TimeSpan.Zero) return "Période terminée, lecture à venir";
        var span = left.TotalDays >= 1 ? $"{left.Days} j {left.Hours} h"
            : left.TotalHours >= 1 ? $"{left.Hours} h {left.Minutes:00}" : $"{Math.Max(1, left.Minutes)} min";
        var local = at.ToLocalTime();
        var day = local.Date == now.ToLocalTime().Date ? "" : local.ToString("dddd d MMMM", Fr) + " à ";
        return $"Réinitialisation dans {span} ({day}{Time(at)})";
    }
}
