using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClaudeUsageTray;

internal enum UsageStatus { Ok, NotLoggedIn, CliNotFound, Timeout, CliError, NoLimits, UnknownFormat }

internal sealed record UsageLimit(string Source, double Percent, DateTimeOffset? ResetsAt, string? ResetText)
{
    public bool IsSession => Source.Equals("Current session", StringComparison.OrdinalIgnoreCase);

    public bool IsWeek => ShortLabel == "Week";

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
    /// <summary>Which Claude Code answered and how, for the log.</summary>
    public string? Via { get; init; }

    public UsageLimit? Session => Limits.FirstOrDefault(l => l.IsSession);

    /// <summary>Weekly limit for all models.</summary>
    public UsageLimit? Week => Limits.FirstOrDefault(l => l.IsWeek);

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

/// <summary>The only file that depends on what Claude Code answers.</summary>
internal static partial class UsageParser
{
    private const string SessionSource = "Current session";
    private const string WeekSource = "Current week (all models)";

    // Claude Code 2.1.292: "Current session: 30% used · resets Dec 2, 11:30pm (America/Toronto)".
    // Claude Code 2.1.347 adds parts before the reset: "58% used · 1h 19m of 5h · resets ...". Any such part is skipped.
    [GeneratedRegex(@"^(?<label>[^:\r\n]+): (?<pct>\d+(?:\.\d+)?)% used(?:\s+·\s+(?!resets )[^·\r\n]+?)*(?:\s+·\s+resets (?<reset>[^\r\n]+?))?\s*$", RegexOptions.Multiline)]
    private static partial Regex LimitLine();

    [GeneratedRegex(@"^(?<when>.+?)(?: \((?<zone>[^)]+)\))?$")]
    private static partial Regex ResetText();

    /// <summary>Answer to the get_usage control request, or null when the line is another message.</summary>
    public static UsageReading? ParseData(string line, string requestId, DateTimeOffset now)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            if (Text(doc.RootElement, "type") != "control_response" || Get(doc.RootElement, "response") is not { } answer
                || Text(answer, "request_id") != requestId) return null;
            if (Text(answer, "subtype") != "success") return UsageReading.Failed(UsageStatus.CliError, now, Text(answer, "error"));
            if (Get(answer, "response") is not { } usage) return UsageReading.Failed(UsageStatus.UnknownFormat, now);
            if (Get(usage, "rate_limits") is not { } rates)
                return UsageReading.Failed(Text(usage, "subscription_type") is null ? UsageStatus.NotLoggedIn : UsageStatus.NoLimits, now);

            var limits = Rows(rates);
            if (limits.Count == 0) limits = Windows(rates);
            return limits.Count > 0 ? new UsageReading(UsageStatus.Ok, limits, now) : UsageReading.Failed(UsageStatus.UnknownFormat, now);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>"limits": one row per limit, including limits this app does not know.</summary>
    private static List<UsageLimit> Rows(JsonElement rates)
    {
        var limits = new List<UsageLimit>();
        if (!rates.TryGetProperty("limits", out var rows) || rows.ValueKind != JsonValueKind.Array) return limits;
        foreach (var row in rows.EnumerateArray())
            if (Text(row, "kind") is { } kind)
                Add(limits, kind switch
                {
                    "session" => SessionSource,
                    "weekly_all" => WeekSource,
                    _ when Text(row, "group") == "weekly" => $"Current week ({ScopeName(row) ?? Words(kind)})",
                    _ => ScopeName(row) ?? Words(kind),
                }, row, "percent");
        return limits;
    }

    /// <summary>Older layout: one property per limit.</summary>
    private static List<UsageLimit> Windows(JsonElement rates)
    {
        var limits = new List<UsageLimit>();
        foreach (var (name, source) in new[] { ("five_hour", SessionSource), ("seven_day", WeekSource),
            ("seven_day_opus", "Current week (Opus)"), ("seven_day_sonnet", "Current week (Sonnet)") })
            if (Get(rates, name) is { } window) Add(limits, source, window, "utilization");
        return limits;
    }

    private static void Add(List<UsageLimit> limits, string source, JsonElement item, string percentName)
    {
        if (!item.TryGetProperty(percentName, out var p) || p.ValueKind != JsonValueKind.Number
            || limits.Any(l => l.Source == source)) return;
        DateTimeOffset? reset = DateTimeOffset.TryParse(Text(item, "resets_at"), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var at) ? at : null;
        limits.Add(new UsageLimit(source, p.GetDouble(), reset, null));
    }

    private static string? ScopeName(JsonElement row)
    {
        if (Get(row, "scope") is not { } scope) return null;
        foreach (var part in new[] { "model", "surface" })
            if ((Text(scope, part) ?? (Get(scope, part) is { } p ? Text(p, "display_name") : null)) is { } name) return name;
        return Text(scope, "display_name");
    }

    /// <summary>"weekly_new_model" becomes "new model".</summary>
    private static string Words(string kind)
        => (kind.StartsWith("weekly_", StringComparison.Ordinal) ? kind[7..] : kind).Replace('_', ' ');

    private static JsonElement? Get(JsonElement item, string name)
        => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    private static string? Text(JsonElement item, string name)
        => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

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
