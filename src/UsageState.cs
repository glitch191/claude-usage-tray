using System.Globalization;

namespace ClaudeUsageTray;

/// <summary>Last successful reading and last error, without any interface.</summary>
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

    /// <summary>5-hour percentage, or null when unknown or past its reset.</summary>
    public double? SessionPercent(DateTimeOffset now)
        => LastGood?.Session is { } s && !(s.ResetsAt <= now) ? s.Percent : null;

    public string Tooltip(DateTimeOffset now)
    {
        if (Last is null) return "Reading Claude usage...";
        if (LastGood is null) return Cut(Last.Message);
        string Text(Func<UsageLimit, bool> hasDetails)
        {
            var lines = LastGood.Limits.Select(l => l.ResetsAt <= now ? $"{l.ShortLabel}: n/a"
                : $"{l.ShortLabel}: {Format.Percent(l.Percent)}{(hasDetails(l) ? Format.TooltipDetail(l, now) : "")}");
            if (IsStale) lines = lines.Append($"Read at {Format.Time(LastGood.At)}");
            return string.Join("\n", lines);
        }

        // Windows allows 127 characters: model limits lose their details first.
        var text = Text(_ => true);
        return text.Length <= 127 ? text : Cut(Text(l => l.IsSession || l.ShortLabel == "Week"));
    }

    private static string Cut(string s) => s.Length <= 127 ? s : s[..124] + "...";
}

/// <summary>One notice per threshold and period, for each limit.</summary>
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
    private static readonly CultureInfo En = CultureInfo.InvariantCulture;

    public static string Percent(double p) => p.ToString("0.#", En) + "%";

    public static string Time(DateTimeOffset t) => t.ToLocalTime().ToString("h:mm tt", En);

    /// <summary>Time left for the 5-hour limit, date and time for the others.</summary>
    public static string TooltipDetail(UsageLimit limit, DateTimeOffset now)
    {
        if (limit.ResetsAt is not { } at) return "";
        if (!limit.IsSession) return $", resets {at.ToLocalTime().ToString("ddd, MMM d", En)}, {Time(at)}";
        var minutes = (int)Math.Ceiling((at - now).TotalMinutes);
        return minutes >= 60 ? $", {minutes / 60} h {minutes % 60} min left" : $", {minutes} min left";
    }

    public static string Reset(UsageLimit limit, DateTimeOffset now)
    {
        if (limit.ResetsAt is not { } at) return limit.ResetText is null ? "" : $"Resets {limit.ResetText}";
        if (at <= now) return "Waiting for next reading";
        DateTimeOffset local = at.ToLocalTime(), today = now.ToLocalTime();
        if (local.Date == today.Date) return $"Resets at {Time(at)}";
        var day = local.Date - today.Date < TimeSpan.FromDays(7) ? "ddd" : "MMM d";
        return $"Resets {local.ToString(day, En)} {Time(at)}";
    }
}
