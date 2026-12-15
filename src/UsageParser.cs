using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClaudeUsageTray;

internal enum UsageStatus { Ok, NotLoggedIn, CliNotFound, Timeout, CliError, NoLimits, UnknownFormat }

internal sealed record UsageLimit(string Source, double Percent, DateTimeOffset? ResetsAt, string? ResetText)
{
    public bool IsSession => Source.Equals("Current session", StringComparison.OrdinalIgnoreCase);

    public string ShortLabel
    {
        get
        {
            if (IsSession) return "5 h";
            var m = Regex.Match(Source, @"^Current week(?: \((.+)\))?$", RegexOptions.IgnoreCase);
            if (!m.Success) return Source;
            return !m.Groups[1].Success || m.Groups[1].Value.Equals("all models", StringComparison.OrdinalIgnoreCase)
                ? "Week" : $"Week ({m.Groups[1].Value})";
        }
    }

    /// <summary>Tooltip title: "5-hour limit", "Weekly limit", "Weekly limit (Opus)".</summary>
    public string TooltipLabel => IsSession ? "5-hour limit"
        : ShortLabel == "Week" ? "Weekly limit" : ShortLabel.StartsWith("Week (", StringComparison.Ordinal) ? "Weekly limit" + ShortLabel[4..] : Source;

    public string LongLabel => IsSession ? "5-hour limit"
        : ShortLabel == "Week" ? "Weekly · all models" : ShortLabel.Replace("Week (", "Weekly · ").TrimEnd(')');
}

/// <param name="Detail">What Claude Code or Windows said about a failure, shown after the message.</param>
internal sealed record UsageReading(UsageStatus Status, IReadOnlyList<UsageLimit> Limits, DateTimeOffset At, string? Detail = null)
{
    public UsageLimit? Session => Limits.FirstOrDefault(l => l.IsSession);

    public static UsageReading Failed(UsageStatus status, DateTimeOffset at, string? detail = null) => new(status, [], at, Clean(detail));

    /// <summary>One line without terminal color codes, at most 200 characters.</summary>
    internal static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var line = Regex.Replace(Regex.Replace(text, @"\x1B\[[0-9;?]*[A-Za-z]", ""), @"\s+", " ").Trim().TrimEnd('.');
        return line.Length == 0 ? null : line.Length > 200 ? line[..199] + "…" : line;
    }

    public string Message => Detail is null || Status == UsageStatus.Ok ? Summary : $"{Summary.TrimEnd('.')}: {Detail}.";

    private string Summary => Status switch
    {
        UsageStatus.Ok => "",
        UsageStatus.NotLoggedIn => "Claude Code is not signed in. Run claude auth login in a terminal.",
        UsageStatus.CliNotFound => "claude.exe was not found. Install Claude Code or check PATH.",
        UsageStatus.Timeout => "Claude Code did not answer in time.",
        UsageStatus.NoLimits => "Claude Code did not return the limits. The app will retry.",
        UsageStatus.UnknownFormat => "Unrecognized answer from Claude Code. Its format may have changed.",
        _ => "Claude Code reported an error.",
    };
}

/// <summary>The only file that depends on the text of /usage.</summary>
internal static partial class UsageParser
{
    // Claude Code 2.1.292: "Current session: 30% used · resets Dec 2, 11:30pm (America/Toronto)".
    // Claude Code 2.1.347 adds parts before the reset: "58% used · 1h 19m of 5h · resets ...". Any such part is skipped.
    [GeneratedRegex(@"^(?<label>[^:\r\n]+): (?<pct>\d+(?:\.\d+)?)% used(?:\s+·\s+(?!resets )[^·\r\n]+?)*(?:\s+·\s+resets (?<reset>[^\r\n]+?))?\s*$", RegexOptions.Multiline)]
    private static partial Regex LimitLine();

    [GeneratedRegex(@"^(?<when>.+?)(?: \((?<zone>[^)]+)\))?$")]
    private static partial Regex ResetText();

    public static UsageReading Parse(string json, DateTimeOffset now)
    {
        string text;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.String)
                return UsageReading.Failed(UsageStatus.UnknownFormat, now);
            if (root.TryGetProperty("is_error", out var error) && error.ValueKind == JsonValueKind.True)
                return UsageReading.Failed(UsageStatus.CliError, now, result.GetString());
            text = result.GetString()!;
        }
        catch (JsonException)
        {
            return UsageReading.Failed(UsageStatus.UnknownFormat, now, json);
        }

        var limits = new List<UsageLimit>();
        foreach (Match m in LimitLine().Matches(text))
        {
            var reset = m.Groups["reset"].Success ? m.Groups["reset"].Value : null;
            limits.Add(new UsageLimit(m.Groups["label"].Value.Trim(),
                double.Parse(m.Groups["pct"].Value, CultureInfo.InvariantCulture),
                reset is null ? null : ParseReset(reset, now), reset));
        }

        if (limits.Count > 0) return new UsageReading(UsageStatus.Ok, limits, now);
        if (text.Contains("using your subscription")) return UsageReading.Failed(UsageStatus.NoLimits, now);
        // Without a linked account, /usage only shows the session cost.
        return UsageReading.Failed(text.Contains("Total duration (API):") ? UsageStatus.NotLoggedIn : UsageStatus.UnknownFormat, now);
    }

    internal static DateTimeOffset? ParseReset(string text, DateTimeOffset now)
    {
        var m = ResetText().Match(text.Trim());
        if (!m.Success) return null;
        var zone = TimeZoneInfo.Local;
        if (m.Groups["zone"].Success)
        {
            if (!TimeZoneInfo.TryFindSystemTimeZoneById(m.Groups["zone"].Value, out var found)) return null;
            zone = found;
        }

        var when = m.Groups["when"].Value;
        var today = TimeZoneInfo.ConvertTime(now, zone).DateTime;

        if (DateTime.TryParseExact(when, ["h:mmtt", "htt"], CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault, out var time))
        {
            var t = today.Date + time.TimeOfDay;
            return At(t < today ? t.AddDays(1) : t, zone);
        }

        // No year given: keep the one that puts the date closest to now.
        DateTime? best = null;
        foreach (var year in new[] { today.Year - 1, today.Year, today.Year + 1 })
            if (DateTime.TryParseExact($"{year} {when}", ["yyyy MMM d, h:mmtt", "yyyy MMM d, htt"],
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                && (best is null || (d - today).Duration() < (best.Value - today).Duration()))
                best = d;
        return best is null ? null : At(best.Value, zone);
    }

    private static DateTimeOffset At(DateTime local, TimeZoneInfo zone) => new(local, zone.GetUtcOffset(local));
}
