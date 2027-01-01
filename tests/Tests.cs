using System.Text.Json;
using ClaudeUsageTray;

internal static class Tests
{
    private static int _failed, _count;

    private static void Is<T>(string name, T actual, T expected)
    {
        _count++;
        if (EqualityComparer<T>.Default.Equals(actual, expected)) return;
        _failed++;
        Console.WriteLine($"FAIL {name}: expected <{expected}>, got <{actual}>");
    }

    private static string Json(string result, bool error = false) => JsonSerializer.Serialize(new { is_error = error, result });

    private const string Intro = "You are currently using your subscription to power your Claude Code usage\n\n";

    private const string Real = Intro
        + "Current session: 30% used · resets Dec 2, 11:30pm (America/Toronto)\n"
        + "Current week (all models): 15% used · resets Dec 7, 11pm (America/Toronto)\n\n"
        + "What's contributing to your limits usage?\nLast 7d · 524 requests · 9 sessions\n"
        + "  65% of your usage was at >150k context\n  Top skills: /plugin-authoring 63%";

    // Answer of Claude Code 2.1.347, which adds the elapsed time before each reset.
    private const string Real2347 = Intro
        + "Current session: 58% used · 1h 19m of 5h · resets Dec 15, 4:40pm (America/Toronto)\n"
        + "Current week (all models): 9% used · day 1 of 7 · resets Dec 21, 11pm (America/Toronto)\n\n"
        + "What's contributing to your usage?\nApproximate · sessions on this machine only · shares overlap\n\n"
        + "Last 24h · 16 requests · 2 sessions\n  100%  Start fresh when you switch tasks · run /clear\n"
        + "  Top MCP servers: ccd_turn 23%\n";

    private const string LoggedOut = "Total cost:            $0.0000\nTotal duration (API):  0s\nUsage:                 0 input, 0 output";

    [STAThread]
    private static int Main(string[] args)
    {
        // Creating a Form must not capture the synchronous waits below.
        Application.EnableVisualStyles();
        WindowsFormsSynchronizationContext.AutoInstall = false;
        var now = DateTimeOffset.Parse("2026-12-02T19:40:00-05:00");
        var r = UsageParser.Parse(Json(Real), now);
        Is("status", r.Status, UsageStatus.Ok);
        Is("count", r.Limits.Count, 2);
        Is("session", r.Session!.Percent, 30d);
        Is("week", r.Limits[1].ShortLabel, "Week");
        Is("session reset", r.Session.ResetsAt!.Value.UtcDateTime, new DateTime(2026, 12, 3, 4, 30, 0));
        Is("week reset", r.Limits[1].ResetsAt!.Value.UtcDateTime, new DateTime(2026, 12, 8, 4, 0, 0));

        var later = DateTimeOffset.Parse("2026-12-15T12:58:00-05:00");
        var n = UsageParser.Parse(Json(Real2347), later);
        Is("2.1.347 status", n.Status, UsageStatus.Ok);
        Is("2.1.347 count", n.Limits.Count, 2);
        Is("2.1.347 session", n.Session!.Percent, 58d);
        Is("2.1.347 labels", string.Join("|", n.Limits.Select(l => l.ShortLabel)), "5 h|Week");
        Is("2.1.347 week", n.Limits[1].Percent, 9d);
        Is("2.1.347 session reset", n.Session.ResetsAt!.Value.UtcDateTime, new DateTime(2026, 12, 15, 21, 40, 0));
        Is("2.1.347 week reset", n.Limits[1].ResetsAt!.Value.UtcDateTime, new DateTime(2026, 12, 22, 4, 0, 0));
        Is("2.1.347 reset text", n.Session.ResetText, "Dec 15, 4:40pm (America/Toronto)");
        var noReset = UsageParser.Parse(Json("Current session: 12% used · 1h 2m of 5h\n"), later);
        Is("extra part without reset", noReset.Session!.Percent, 12d);
        Is("extra part without reset time", noReset.Session.ResetsAt.HasValue, false);
        Is("two extra parts", UsageParser.Parse(Json("Current session: 4% used · a · b · resets 1am (America/Toronto)"), later).Session!.ResetText, "1am (America/Toronto)");

        var localNow = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 2, 10, 0, 0)));
        Is("labels", string.Join("|", r.Limits.Select(l => l.LongLabel)), "5-hour limit|Weekly · all models");
        Is("reset today", Format.Reset(new("x", 1, localNow.AddHours(3.5), null), localNow), "Resets at 1:30 PM");
        Is("reset this week", Format.Reset(new("x", 1, localNow.AddDays(5), null), localNow), "Resets Mon 10:00 AM");
        Is("reset later", Format.Reset(new("x", 1, localNow.AddDays(7), null), localNow), "Resets Dec 9 10:00 AM");
        Is("model label", new UsageLimit("Current week (Opus)", 1, null, null).LongLabel, "Weekly · Opus");
        Is("signed out", UsageParser.Parse(Json(LoggedOut), now).Status, UsageStatus.NotLoggedIn);
        Is("no limits", UsageParser.Parse(Json(Intro), now).Status, UsageStatus.NoLimits);
        Is("unknown", UsageParser.Parse(Json("hello"), now).Status, UsageStatus.UnknownFormat);
        Is("CLI error", UsageParser.Parse(Json("x", true), now).Status, UsageStatus.CliError);
        Is("CLI error detail", UsageParser.Parse(Json("API Error: 401 \u001b[31mexpired\u001b[0m\n", true), now).Message,
            "Claude Code reported an error: API Error: 401 expired.");
        Is("no detail", UsageReading.Failed(UsageStatus.CliError, now).Message, "Claude Code reported an error.");
        Is("blank detail", UsageReading.Failed(UsageStatus.CliError, now, " \n ").Message, "Claude Code reported an error.");
        Is("stderr detail", UsageReading.Failed(UsageStatus.CliError, now, "error: unknown option '--safe-mode'\n").Message,
            "Claude Code reported an error: error: unknown option '--safe-mode'.");
        Is("long detail", UsageReading.Failed(UsageStatus.CliError, now, new string('x', 500)).Detail!.Length, 200);
        Is("bad JSON detail", UsageParser.Parse("not json", now).Message,
            "Unrecognized answer from Claude Code. Its format may have changed: not json.");
        foreach (var bad in new[] { "", "{", "[]", "null", "{\"result\":3}" })
            Is($"JSON <{bad}>", UsageParser.Parse(bad, now).Status, UsageStatus.UnknownFormat);

        var week = UsageParser.Parse(Json("Current week (Opus): 7.5% used"), now);
        Is("model", week.Limits[0].ShortLabel, "Week (Opus)");
        Is("decimal", Format.Percent(week.Limits[0].Percent), "7.5%");
        Is("no session", week.Session is null, true);
        Is("year change", UsageParser.ParseReset("Jan 2, 3am (America/Toronto)", DateTimeOffset.Parse("2026-12-30T12:00:00-05:00"))!.Value.Year, 2027);
        Is("time only", UsageParser.ParseReset("1am (America/Toronto)", now)!.Value.UtcDateTime, new DateTime(2026, 12, 3, 6, 0, 0));
        Is("unknown zone", UsageParser.ParseReset("1am (No/Where)", now).HasValue, false);
        Is("unknown text", UsageParser.ParseReset("tomorrow", now).HasValue, false);

        var state = new UsageState();
        Is("start", state.SessionPercent(now).HasValue, false);
        state.Apply(r);
        var weekReset = r.Limits[1].ResetsAt!.Value.ToLocalTime().ToString("ddd, MMM d, h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
        Is("tooltip", state.Tooltip(now), $"5-hour limit: 30%\nResets in 3 h 50 min\nWeekly limit: 15%\nResets {weekReset}");
        Is("tooltip minutes", state.Tooltip(now.AddHours(3)).Split('\n')[1], "Resets in 50 min");
        Is("tooltip past reset", state.Tooltip(now.AddHours(4)).Split('\n')[0], "5-hour limit: n/a");
        Is("tooltip past reset line", state.Tooltip(now.AddHours(4)).Split('\n')[1], "Weekly limit: 15%");
        var many = new UsageState();
        many.Apply(new UsageReading(UsageStatus.Ok, [.. r.Limits, new("Current week (Opus)", 7, now.AddDays(3), null), new("Current week (Sonnet)", 8, now.AddDays(3), null)], now));
        Is("long tooltip", many.Tooltip(now).Length <= 127 && many.Tooltip(now).EndsWith("Week (Sonnet): 8%"), true);
        Is("long tooltip keeps resets", many.Tooltip(now).Split('\n')[1], "Resets in 3 h 50 min");
        var three = new UsageState();
        three.Apply(new UsageReading(UsageStatus.Ok, [.. r.Limits, new("Current week (Opus)", 7, now.AddDays(3), null)], now));
        Is("model title", three.Tooltip(now).Split('\n')[4], "Weekly limit (Opus): 7%");
        state.Apply(UsageReading.Failed(UsageStatus.Timeout, now));
        Is("value kept", state.SessionPercent(now), 30d);
        Is("stale", state.IsStale, true);
        Is("past period", state.SessionPercent(now.AddHours(5)).HasValue, false);

        var tracker = new ThresholdTracker();
        UsageReading At(double p, DateTimeOffset reset) => new(UsageStatus.Ok, [new("Current session", p, reset, null)], now);
        var end = now.AddHours(4);
        Is("74", tracker.Check(At(74.9, end)).Count, 0);
        Is("75", tracker.Check(At(75, end)).Count, 1);
        Is("75 again", tracker.Check(At(80, end)).Count, 0);
        Is("90", tracker.Check(At(90, end)).Single().Threshold, 90);
        Is("90 again", tracker.Check(At(95, end)).Count, 0);
        Is("new period", tracker.Check(At(76, end.AddHours(5))).Count, 1);

        foreach (var (w, h) in new[] { (1920, 1080), (2560, 1440), (2560, 1080), (3440, 1440), (1280, 720) })
            foreach (var z in new[] { 50, 75, 100, 125, 150, 200 })
            {
                var settings = new AppSettings(null);
                settings.SetZoom(z);
                using var panel = new UsagePanel(state, settings);
                using var bitmap = new Bitmap(1, 1);
                using var g = Graphics.FromImage(bitmap);
                var area = new Rectangle(0, 0, w, h - 48);
                var size = panel.Measure(g, now);
                var place = UsagePanel.Place(area, size, 12);
                Is($"panel fits {w}x{h} at {z}%", area.Contains(place) && place.Size == size, true);
            }

        var keySettings = new AppSettings(null);
        using (var panel = new UsagePanel(state, keySettings))
        {
            var onKeyDown = typeof(UsagePanel).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            void Press(Keys keys) => onKeyDown.Invoke(panel, [new KeyEventArgs(keys)]);
            Press(Keys.Control | Keys.Oemplus);
            Is("zoom in", keySettings.Zoom, 150);
            Press(Keys.Control | Keys.OemMinus);
            Press(Keys.Control | Keys.Subtract);
            Is("zoom out", keySettings.Zoom, 100);
            Press(Keys.Control | Keys.D0);
            Is("zoom reset", keySettings.Zoom, 125);
            Press(Keys.Oemplus);
            Is("no zoom without Ctrl", keySettings.Zoom, 125);
        }

        var file0 = Path.Combine(Path.GetTempPath(), $"claude-usage-tray-{Guid.NewGuid():N}.json");
        var saved = new AppSettings(file0);
        Is("default zoom", saved.Zoom, 125);
        saved.SetZoom(500);
        Is("zoom limit", saved.Zoom, 200);
        saved.SetZoom(0);
        Is("zoom minimum", saved.Zoom, 50);
        saved.SetZoom(200);
        Is("zoom kept", new AppSettings(file0).Zoom, 200);
        Is("default interval", saved.Interval, 5);
        saved.SetInterval(15);
        saved.SetInterval(7);
        var reloaded = new AppSettings(file0);
        Is("interval and zoom kept", (reloaded.Interval, reloaded.Zoom), (15, 200));
        File.WriteAllText(file0, "{\"intervalMinutes\":0,\"zoom\":\"x\"}");
        Is("invalid values", (new AppSettings(file0).Interval, new AppSettings(file0).Zoom), (5, 125));
        var custom = new IconStyle("Segoe UI", FontStyle.Italic, Color.FromArgb(255, 18, 52, 86));
        saved.SetIcon(custom);
        Is("icon kept", new AppSettings(file0).Icon, custom);
        saved.SetIcon(IconStyle.Default);
        Is("icon restored", new AppSettings(file0).Icon, IconStyle.Default);
        File.WriteAllText(file0, "{\"iconFont\":3,\"iconStyle\":99,\"iconColor\":\"red\"}");
        Is("invalid icon", new AppSettings(file0).Icon, IconStyle.Default);
        Is("hex", IconStyle.FromHex("#123456"), Color.FromArgb(255, 18, 52, 86));
        Is("ink on light", IconStyle.Ink(Color.White), Color.Black);
        Is("ink on dark", IconStyle.Ink(Color.Navy), Color.White);
        var drawn = 0;
        foreach (var family in Fonts.Families.Append("No Such Font"))
            using (TrayGlyph.Draw(42, false, 16, custom with { Family = family })) drawn++;
        Is("every font draws", drawn, Fonts.Families.Count + 1);
        using (var blue = TrayGlyph.Draw(50, false, 32, custom)) Is("custom color", blue.GetPixel(16, 1), custom.Color);
        using (var hot = TrayGlyph.Draw(95, false, 32, custom)) Is("critical color", hot.GetPixel(16, 1), Theme.Light.Critical);
        using (var warm = TrayGlyph.Draw(80, false, 32, custom)) Is("warning color", warm.GetPixel(16, 1), IconStyle.Warning);
        Is("ink on default", IconStyle.Ink(IconStyle.Default.Color), Color.White);
        using (var dialog = new IconDialog(custom)) Is("dialog keeps choices", dialog.Result, custom);
        Is("font fallback", Fonts.Pick("No Such Font", "Segoe UI"), "Segoe UI");
        using (var font = new Font(Fonts.Label, 20, GraphicsUnit.Pixel)) Is("label font loads", font.Name, Fonts.Label);
        using (var font = new Font(Fonts.Panel, 20, GraphicsUnit.Pixel)) Is("text font loads", font.Name, Fonts.Panel);
        File.WriteAllText(file0, "{broken");
        Is("broken settings", new AppSettings(file0).Zoom, 125);
        Is("updates on by default", new AppSettings(file0).AutoUpdate, true);
        var updates = new AppSettings(file0);
        updates.SetAutoUpdate(false);
        Is("updates off kept", new AppSettings(file0).AutoUpdate, false);
        File.WriteAllText(file0, "{\"autoUpdate\":\"no\"}");
        Is("invalid updates value", new AppSettings(file0).AutoUpdate, true);

        Is("icon limit by default", new AppSettings(file0).Shows, IconShows.Session);
        var shown = new AppSettings(file0);
        var changes = 0;
        shown.ShowsChanged += () => changes++;
        shown.SetShows(IconShows.Alternate);
        shown.SetShows(IconShows.Alternate);
        Is("icon limit changed once", changes, 1);
        Is("icon limit kept", new AppSettings(file0).Shows, IconShows.Alternate);
        Is("other settings kept", new AppSettings(file0).Zoom, shown.Zoom);
        File.WriteAllText(file0, "{\"iconShows\":\"2\"}");
        Is("invalid icon limit", new AppSettings(file0).Shows, IconShows.Session);

        IconTests(now);
        UpdaterTests();
        MotionTests(now);
        LogTests(now);
        DataTests(now);
        File.Delete(file0);

        Environment.SetEnvironmentVariable("ANTHROPIC_BASE_URL", "x");
        Environment.SetEnvironmentVariable("CLAUDE_CODE_TEST", "x");
        var env = ClaudeCli.StartInfo("claude.exe").Environment;
        Is("clean environment", env.ContainsKey("ANTHROPIC_BASE_URL") || env.ContainsKey("CLAUDE_CODE_TEST"), false);

        using (var missing = new ClaudeCli(@"C:\missing\claude.exe", TimeSpan.FromSeconds(1)))
            Is("CLI not found", missing.ReadAsync().GetAwaiter().GetResult().Status, UsageStatus.CliNotFound);
        // where.exe rejects the arguments, prints an error and exits with code 2, like an older claude.exe.
        using (var failing = new ClaudeCli(Path.Combine(Environment.SystemDirectory, "where.exe"), TimeSpan.FromSeconds(10)))
        {
            var failed = failing.ReadAsync().GetAwaiter().GetResult();
            Is("CLI stderr status", failed.Status, UsageStatus.CliError);
            Is("CLI stderr shown", failed.Message.StartsWith("Claude Code reported an error: ERROR: ", StringComparison.Ordinal), true);
        }

        if (args is ["--live"])
            using (var cli = new ClaudeCli(null, TimeSpan.FromSeconds(30)))
            {
                var live = cli.ReadAsync().GetAwaiter().GetResult();
                Is("live reading", live.Status, UsageStatus.Ok);
                foreach (var l in live.Limits) Console.WriteLine($"{l.LongLabel}: {Format.Percent(l.Percent)}; {Format.Reset(l, DateTimeOffset.Now)}");
            }
        // Too short for the real CLI: it must be stopped.
        if (args is ["--live"])
            using (var cli = new ClaudeCli(null, TimeSpan.FromMilliseconds(50)))
                Is("timeout", cli.ReadAsync().GetAwaiter().GetResult().Status, UsageStatus.Timeout);

        if (args is ["--screenshots", var folder])
        {
            Directory.CreateDirectory(folder);
            var sample = new UsageState();
            sample.Apply(UsageParser.Parse(Json(Real), now) with { At = now });
            var settings = new AppSettings(null);
            using (var panel = new UsagePanel(sample, settings))
            {
                panel.ShowNear(Point.Empty);
                Capture(panel, Path.Combine(folder, "main-view.png"));
            }
            using var dialog = new IconDialog(IconStyle.Default);
            dialog.Show();
            Capture(dialog, Path.Combine(folder, "customize-icon.png"));
        }
        if (args is ["--render", var file]) Render(file, r, now);
        if (args is ["--icons", var icons]) Icons(icons);
        if (args is ["--frames", var frames]) Frames(frames, now);

        Console.WriteLine($"{_count - _failed}/{_count} passed");
        return _failed == 0 ? 0 : 1;
    }

    private static string Release(string tag, string? digest, bool draft = false, bool prerelease = false, string? url = null, long size = 4)
        => JsonSerializer.Serialize(new
        {
            tag_name = tag,
            draft,
            prerelease,
            assets = new object[]
            {
                new { name = $"claude-usage-tray-{tag}-windows.exe.sha256", browser_download_url = "x", digest, size = 104 },
                new
                {
                    name = $"claude-usage-tray-{tag}-windows.exe",
                    browser_download_url = url ?? $"https://github.com/{Updater.Repository}/releases/download/{tag}/claude-usage-tray-{tag}-windows.exe",
                    digest,
                    size,
                },
            },
        });

    private static void UpdaterTests()
    {
        var bytes = "test"u8.ToArray();
        var good = "sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        Is("tag", Updater.ParseTag("v0.1.5"), new Version(0, 1, 5));
        Is("tag without v", Updater.ParseTag("1.2.3"), new Version(1, 2, 3));
        Is("pre-release tag", Updater.ParseTag("v1.0.0-beta"), null);
        Is("short tag", Updater.ParseTag("v1.0"), null);
        Is("assembly version", Updater.Normalize(new Version(0, 1, 4, 0)), new Version(0, 1, 4));

        var release = Updater.ParseRelease(Release("v0.1.5", good));
        Is("release asset", release?.Exe.Name, "claude-usage-tray-v0.1.5-windows.exe");
        Is("release hash", release?.Exe.Sha256, good[7..]);
        Is("release version", release?.Version, new Version(0, 1, 5));
        Is("upper-case hash", Updater.ParseRelease(Release("v0.1.5", good.ToUpperInvariant().Replace("SHA256", "sha256")))?.Exe.Sha256, good[7..]);
        Is("draft", Updater.ParseRelease(Release("v0.1.5", good, draft: true)), null);
        Is("pre-release", Updater.ParseRelease(Release("v0.1.5", good, prerelease: true)), null);
        Is("no hash", Updater.ParseRelease(Release("v0.1.5", null)), null);
        Is("other hash type", Updater.ParseRelease(Release("v0.1.5", "md5:" + good[7..])), null);
        Is("other repository", Updater.ParseRelease(Release("v0.1.5", good, url: "https://github.com/someone/else/releases/download/v0.1.5/a.exe")), null);
        Is("plain http", Updater.ParseRelease(Release("v0.1.5", good, url: $"http://github.com/{Updater.Repository}/releases/download/v0.1.5/a.exe")), null);
        Is("no size", Updater.ParseRelease(Release("v0.1.5", good, size: 0)), null);
        Is("bad JSON release", Updater.ParseRelease("{"), null);

        using (var feed = new Updater(new FakeHandler(_ => Release("v0.1.5", good))))
        {
            Is("newer found", feed.CheckAsync(new Version(0, 1, 4), CancellationToken.None).GetAwaiter().GetResult()?.Tag, "v0.1.5");
            Is("same version ignored", feed.CheckAsync(new Version(0, 1, 5), CancellationToken.None).GetAwaiter().GetResult(), null);
            Is("no downgrade", feed.CheckAsync(new Version(0, 2, 0), CancellationToken.None).GetAwaiter().GetResult(), null);
        }

        var folder = Directory.CreateTempSubdirectory("claude-usage-tray-test-").FullName;
        try
        {
            var asset = Updater.ParseRelease(Release("v0.1.5", good))!.Exe;
            using (var ok = new Updater(new FakeHandler(_ => bytes)))
            {
                var file = ok.DownloadAsync(asset, folder, CancellationToken.None).GetAwaiter().GetResult();
                Is("download content", File.ReadAllText(file), "test");
            }
            foreach (var (name, body) in new[] { ("wrong hash", "TEST"u8.ToArray()), ("short download", "tes"u8.ToArray()), ("long download", "tests"u8.ToArray()) })
                using (var bad = new Updater(new FakeHandler(_ => body)))
                {
                    var failed = false;
                    try { bad.DownloadAsync(asset, folder, CancellationToken.None).GetAwaiter().GetResult(); }
                    catch (InvalidDataException) { failed = true; }
                    Is(name + " refused", failed && !File.Exists(Path.Combine(folder, "claude-usage-tray.exe.download")), true);
                }

            var exe = Path.Combine(folder, "claude-usage-tray.exe");
            var download = Path.Combine(folder, "claude-usage-tray.exe.download");
            File.WriteAllText(exe, "old");
            File.WriteAllText(download, "new");
            File.WriteAllText(exe + ".old", "older");
            Updater.Swap(exe, download);
            Is("swap installs", File.ReadAllText(exe), "new");
            Is("swap keeps old", File.ReadAllText(exe + ".old"), "old");
            Is("swap uses download", File.Exists(download), false);
            Directory.CreateDirectory(download);
            var rolledBack = false;
            try { Updater.Swap(exe, download); }
            catch (IOException) { rolledBack = true; }
            catch (UnauthorizedAccessException) { rolledBack = true; }
            Is("failed swap rolls back", rolledBack && File.ReadAllText(exe) == "new", true);
            Directory.Delete(download);
            Updater.CleanUp(exe);
            Is("clean up", File.Exists(exe + ".old"), false);
            Is("dev build cannot install", Updater.CanInstall, false);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    // Shape of the get_usage answer of Claude Code 2.1.292, 2.1.347 and 2.1.354.
    private static string Data(string rates, string plan = "\"pro\"", string id = "u")
        => $$"""{"type":"control_response","response":{"subtype":"success","request_id":"{{id}}","response":{"subscription_type":{{plan}},"rate_limits_available":true,"rate_limits":{{rates}} } } }""";

    private const string Window5 = """ "five_hour":{"utilization":29,"resets_at":"2026-12-21T21:40:00+00:00"} """;
    private const string Window7 = """ "seven_day":{"utilization":71,"resets_at":"2026-12-22T04:00:00+00:00"} """;
    private const string Row5 = """{"kind":"session","group":"session","percent":29,"resets_at":"2026-12-21T21:40:00+00:00","scope":null,"percent_precise":28.5}""";
    private const string Row7 = """{"kind":"weekly_all","group":"weekly","percent":71,"resets_at":"2026-12-22T04:00:00+00:00","scope":null}""";

    private static void DataTests(DateTimeOffset now)
    {
        static string Labels(UsageReading? r) => string.Join("|", r!.Limits.Select(l => $"{l.LongLabel} {Format.Percent(l.Percent)}"));
        UsageReading? Read(string line) => UsageParser.ParseData(line, "u", now);

        var both = Read(Data($$"""{ {{Window5}}, {{Window7}}, "seven_day_opus":null, "limits":[{{Row5}},{{Row7}}]}"""));
        Is("data", Labels(both), "5-hour limit 29%|Weekly · all models 71%");
        Is("data session reset", both!.Session!.ResetsAt!.Value.UtcDateTime, new DateTime(2026, 12, 21, 21, 40, 0));
        Is("data without rows", Labels(Read(Data($$"""{ {{Window5}}, {{Window7}}, "seven_day_opus":null}"""))), "5-hour limit 29%|Weekly · all models 71%");
        Is("data model window", Labels(Read(Data("""{"seven_day_opus":{"utilization":7.5,"resets_at":null}}"""))), "Weekly · Opus 7.5%");
        string Row(string kind, string group, string scope) => Labels(Read(Data($$"""{"limits":[{"kind":"{{kind}}","group":"{{group}}","percent":5,"scope":{{scope}}}]}""")));
        Is("scoped model", Row("weekly_scoped", "weekly", """{"model":{"display_name":"Opus"}}"""), "Weekly · Opus 5%");
        Is("scoped model name", Row("weekly_scoped", "weekly", """{"model":"Sonnet"}"""), "Weekly · Sonnet 5%");
        Is("new weekly limit", Row("weekly_new_model", "weekly", "null"), "Weekly · new model 5%");
        Is("new limit", Row("monthly", "month", "null"), "monthly 5%");
        Is("repeated row", Read(Data($$"""{"limits":[{{Row5}},{{Row5}}]}"""))!.Limits.Count, 1);
        Is("row without percent", Labels(Read(Data($$"""{"limits":[{"kind":"weekly_all","group":"weekly","percent":null},{{Row5}}]}"""))), "5-hour limit 29%");
        Is("data signed out", Read(Data("null", "null"))!.Status, UsageStatus.NotLoggedIn);
        Is("data no limits", Read(Data("null"))!.Status, UsageStatus.NoLimits);
        Is("data unknown", Read(Data("""{"renamed":1}"""))!.Status, UsageStatus.UnknownFormat);
        Is("data refused", Read("""{"type":"control_response","response":{"subtype":"error","request_id":"u","error":"Unsupported control request subtype: get_usage"}}""")!.Message,
            "Claude Code reported an error: Unsupported control request subtype: get_usage.");
        foreach (var other in new[] { "", "text", "[]", "3", "{\"type\":\"system\"}", Data("{}", id: "other") })
            Is($"other line <{other}>", Read(other) is null, true);
        Is("answer named in the log", TrayContext.Describe(both with { Via = "Claude Code 2.1.354, data" }, TimeSpan.FromSeconds(1)),
            "Reading in 1.0 s: 5-hour limit 29%, Weekly · all models 71%. [Claude Code 2.1.354, data]");

        var folder = Directory.CreateTempSubdirectory("claude-usage-tray-cli-").FullName;
        try
        {
            string local = Path.Combine(folder, "local"), roaming = Path.Combine(folder, "roaming");
            string Exe(params string[] parts)
            {
                var file = Path.Combine([folder, .. parts, "claude.exe"]);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, "");
                return file;
            }
            Is("no desktop app", ClaudeCli.Bundled(local, roaming), null);
            var old = Exe("roaming", "Claude", "claude-code", "2.1.99");
            Is("desktop app", ClaudeCli.Bundled(local, roaming), old);
            var latest = Exe("local", "Claude-Data", "claude_x", "claude-code", "2.1.354", "3c0b");
            Is("newest desktop version", ClaudeCli.Bundled(local, roaming), latest);

            // Stand-in for claude.exe: one answer to the data request, another to /usage.
            var fake = Path.Combine(folder, "claude.cmd");
            File.WriteAllText(fake, "@echo off\r\necho %* | findstr stream-json >nul && (type \"%~dp0data.txt\") || (type \"%~dp0text.txt\")\r\n");
            UsageReading Ask(string data, string text)
            {
                File.WriteAllText(Path.Combine(folder, "data.txt"), data + "\n");
                File.WriteAllText(Path.Combine(folder, "text.txt"), text);
                using var cli = new ClaudeCli(fake, TimeSpan.FromSeconds(10));
                return cli.ReadAsync().GetAwaiter().GetResult();
            }
            var good = "{\"type\":\"system\"}\n" + Data($$"""{"limits":[{{Row5}}]}""", id: "usage");
            var used = Ask(good, Json(Real2347));
            Is("data used first", (used.Session!.Percent, used.Via!.EndsWith(", data")), (29d, true));
            var refused = Ask("""{"type":"control_response","response":{"subtype":"error","request_id":"usage","error":"Unsupported"}}""", Json(Real2347));
            Is("text used when data is refused", (refused.Session!.Percent, refused.Via!.EndsWith("text because data gave CliError")), (58d, true));
            Is("text used without a data answer", Ask("", Json(Real2347)).Session!.Percent, 58d);
            Is("both failed", Ask("", Json("hello")).Status, UsageStatus.UnknownFormat);
            Is("both signed out", Ask(Data("null", "null", "usage"), Json(LoggedOut)).Status, UsageStatus.NotLoggedIn);
        }
        finally
        {
            Directory.Delete(folder, true);
        }

    }

    private static void LogTests(DateTimeOffset now)
    {
        Is("log line", Log.Line(now, "Reading\r\nfailed"), "2026-12-02 19:40:00.000 -05:00  Reading failed");
        Is("long line cut", Log.Line(now, new string('x', 5000)).Length, "2026-12-02 19:40:00.000 -05:00  ".Length + 1000);
        Is("old log name", Path.GetFileName(Log.OldFile(@"C:\x\log.txt")), "log.old.txt");

        var ok = new UsageReading(UsageStatus.Ok, [new("Current session", 58, null, null), new("Current week (all models)", 9, null, null)], now);
        Is("reading logged", TrayContext.Describe(ok, TimeSpan.FromMilliseconds(740)), "Reading in 0.7 s: 5-hour limit 58%, Weekly · all models 9%.");
        var failed = UsageReading.Failed(UsageStatus.CliError, now, "exit code 1");
        Is("failure logged", TrayContext.Describe(failed, TimeSpan.FromSeconds(2)), $"Reading failed in 2.0 s: {failed.Message}");

        var folder = Directory.CreateTempSubdirectory("claude-usage-tray-log-").FullName;
        try
        {
            var file = Path.Combine(folder, "logs", "log.txt");
            Log.File = file;
            Log.Write("first");
            Log.Write("second");
            var lines = File.ReadAllLines(file);
            Is("log appends", (lines.Length, lines[0].EndsWith("  first"), lines[1].EndsWith("  second")), (2, true, true));
            File.WriteAllText(file, new string('x', (int)Log.MaxSize - 10));
            Log.Write("after the limit");
            Is("log rotates", (File.Exists(Log.OldFile(file)), File.ReadAllLines(file).Length), (true, 1));
            Is("old log kept", new FileInfo(Log.OldFile(file)).Length, Log.MaxSize - 10);
            using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Log.Write("while locked");
            Is("locked log does not throw", File.ReadAllLines(file).Length, 1);
            Log.File = null;
            Log.Write("nowhere");
            Is("log off writes nothing", File.ReadAllLines(file).Length, 1);
        }
        finally
        {
            Log.File = null;
            Directory.Delete(folder, true);
        }
    }

    private static bool SamePixels(Bitmap a, Bitmap b)
    {
        for (var y = 0; y < a.Height; y++)
            for (var x = 0; x < a.Width; x++)
                if (a.GetPixel(x, y) != b.GetPixel(x, y)) return false;
        return true;
    }

    private static void MotionTests(DateTimeOffset now)
    {
        Is("ease start", Motion.Ease(0), 0d);
        Is("ease end", Motion.Ease(1), 1d);
        Is("ease fast start", Motion.Ease(0.5) > 0.5, true);
        Is("ease clamps", Motion.Ease(2), 1d);
        Is("progress", Motion.Progress(100, 150, 100), 0.5);
        Is("progress ends", Motion.Progress(100, 900, 100), 1d);
        Is("mix", Motion.Mix(Color.Black, Color.White, 0.5), Color.FromArgb(255, 128, 128, 128));
        _ = Motion.Enabled;

        var bars = new BarMotion(200);
        Is("unknown bar", bars.Value("a", 40, 0), 40d);
        bars.Set("a", 40, 1000, animate: true);
        Is("first value jumps", bars.Value("a", 40, 1000), 40d);
        bars.Set("a", 80, 1000, animate: true);
        Is("glide starts", bars.Value("a", 80, 1000), 40d);
        var middle = bars.Value("a", 80, 1100);
        Is("glide moves", middle > 60 && middle < 80, true);
        Is("glide running", bars.IsRunning(1100), true);
        Is("glide ends", bars.Value("a", 80, 1200), 80d);
        Is("glide stopped", bars.IsRunning(1200), false);
        bars.Set("a", 80, 1300, animate: true);
        Is("same target keeps still", bars.IsRunning(1300), false);
        bars.Set("a", 20, 1300, animate: false);
        Is("no animation jumps", (bars.Value("a", 20, 1300), bars.IsRunning(1300)), (20d, false));
        bars.Set("a", 60, 2000, animate: true);
        bars.Set("a", 70, 2100, animate: true);
        var resumed = bars.State("a", 70, 2100);
        Is("new target starts from the shown value", resumed.From > 20 && resumed.From < 60, true);

        var style = IconStyle.Default;
        var f37 = TrayGlyph.Face(37.4, false, style);
        var f38 = TrayGlyph.Face(38, false, style);
        var f80 = TrayGlyph.Face(80, false, style);
        Is("face text", (f37.Text, f80.Back), ("37", IconStyle.Warning));
        using (var start = TrayGlyph.Draw(f37, f38, 0, 32, style))
        using (var still = TrayGlyph.Draw(37.4, false, 32, style))
            Is("roll starts on the old number", SamePixels(start, still), true);
        using (var end = TrayGlyph.Draw(f37, f38, 1, 32, style))
        using (var still = TrayGlyph.Draw(38, false, 32, style))
            Is("roll ends on the new number", SamePixels(end, still), true);
        using (var mid = TrayGlyph.Draw(f37, f38, 0.5, 32, style))
        using (var a = TrayGlyph.Draw(37.4, false, 32, style))
        using (var b = TrayGlyph.Draw(38, false, 32, style))
        {
            Is("roll is between", SamePixels(mid, a) || SamePixels(mid, b), false);
            // The tens digit does not move: its column is the same at the start and halfway.
            var still = true;
            for (var y = 0; y < 32; y++)
                for (var x = 0; x < 13; x++)
                    if (mid.GetPixel(x, y) != a.GetPixel(x, y)) still = false;
            Is("unchanged digit stays", still, true);
        }
        using (var fade = TrayGlyph.Draw(f37, f80, 0.5, 32, style))
            Is("background fades", fade.GetPixel(16, 1), Motion.Mix(style.Color, IconStyle.Warning, 0.5));
        using (var up = TrayGlyph.Draw(f37, f38, 0.3, 32, style))
        using (var down = TrayGlyph.Draw(f38, f37, 0.3, 32, style))
            Is("rolls up or down", SamePixels(up, down), false);
        foreach (var (x, y) in new[] { ("9", "10"), ("99", "100"), ("?", "5"), ("5", "?") })
            using (TrayGlyph.Draw(new GlyphFace(x, style.Color), new GlyphFace(y, style.Color), 0.5, 16, style)) { }
        Is("length changes draw", true, true);

        var light = Theme.Light;
        Is("bar keeps its color before the threshold", UsagePanel.BarColor(light, false, 70, 58, 82), light.Accent);
        Is("bar fades after the threshold", UsagePanel.BarColor(light, false, 78.5, 58, 82), Motion.Mix(light.Accent, light.Warning, 0.5));
        Is("bar ends on its color", UsagePanel.BarColor(light, false, 82, 58, 82), light.Warning);
        Is("falling bar fades below", UsagePanel.BarColor(light, false, 70, 80, 65), Motion.Mix(light.Warning, light.Accent, 0.5));
        Is("bar crossing two thresholds", UsagePanel.BarColor(light, false, 80, 50, 95), Motion.Mix(light.Accent, light.Critical, 0.25));
        Is("bar within one level", UsagePanel.BarColor(light, false, 30, 20, 40), light.Accent);

        var state = new UsageState();
        state.Apply(new UsageReading(UsageStatus.Ok, [new("Current session", 70, now.AddHours(2), null)], now));
        long clock = 0;
        using var panel = new UsagePanel(state, new AppSettings(null)) { };
        panel.Clock = () => clock;
        panel.Retarget(false);
        state.Apply(new UsageReading(UsageStatus.Ok, [new("Current session", 80, now.AddHours(2), null)], now));
        panel.Retarget(true);
        using var image = new Bitmap(500, 200);
        using (var g = Graphics.FromImage(image)) Is("panel draws while gliding", panel.Render(g, now, true, Theme.Light) > 0, true);
    }

    /// <summary>Frames of the icon and the panel animations, for review.</summary>
    private static void IconTests(DateTimeOffset now)
    {
        UsageLimit session = new("Current session", 10, now.AddHours(2), null), week = new("Current week (all models)", 92, now.AddDays(3), null),
            model = new("Current week (Opus)", 50, now.AddDays(3), null);
        static UsageState State(DateTimeOffset at, params UsageLimit[] limits)
        {
            var state = new UsageState();
            state.Apply(new UsageReading(UsageStatus.Ok, limits, at));
            return state;
        }
        var both = State(now, session, model, week);
        Is("icon session", both.IconValue(IconShows.Session, true, now), (10d, false));
        Is("icon week", both.IconValue(IconShows.Week, false, now), (92d, true));
        Is("icon first turn", both.IconValue(IconShows.Alternate, false, now), (10d, false));
        Is("icon second turn", both.IconValue(IconShows.Alternate, true, now), (92d, true));
        Is("icon session past reset", both.IconValue(IconShows.Alternate, false, now.AddHours(3)), (92d, true));
        Is("icon week past reset", both.IconValue(IconShows.Week, false, now.AddDays(4)), (null, true));
        Is("icon no week", State(now, session, model).IconValue(IconShows.Alternate, true, now), (10d, false));
        Is("icon no week, week chosen", State(now, session).IconValue(IconShows.Week, false, now), (null, true));
        Is("icon no session", State(now, week).IconValue(IconShows.Alternate, false, now), (92d, true));
        Is("icon nothing", new UsageState().IconValue(IconShows.Alternate, true, now), (null, false));

        var style = IconStyle.Default;
        foreach (var size in new[] { 16, 20, 24, 28, 32, 40, 48 })
            foreach (var percent in new double?[] { 8, 32, 100, null })
            {
                GlyphFace plain = TrayGlyph.Face(percent, false, style), marked = TrayGlyph.Face(percent, false, style, true);
                using var without = TrayGlyph.Draw(plain, plain, 1, size, style);
                using var with = TrayGlyph.Draw(marked, marked, 1, size, style);
                var line = TrayGlyph.WeekLine(size);
                var middle = (X: size / 2, Y: line.Y);
                Is($"week line {size} {percent}", with.GetPixel(middle.X, middle.Y).ToArgb(), IconStyle.Ink(marked.Back).ToArgb());
                Is($"no week line {size} {percent}", without.GetPixel(middle.X, middle.Y).ToArgb(), plain.Back.ToArgb());
                // The row above stays free, so the line never touches the digits.
                var free = true;
                for (var x = line.Left; x < line.Right; x++) free &= with.GetPixel(x, line.Y - 1).ToArgb() == marked.Back.ToArgb();
                Is($"gap above the line {size} {percent}", free, true);
            }
    }

    /// <summary>Icons without and with the weekly line, at real size and enlarged.</summary>
    private static void Icons(string file)
    {
        var sizes = new[] { 16, 20, 24, 32 };
        var cases = new (double? Percent, bool IsWeek)[] { (32, false), (32, true), (72, true), (80, true), (92, true), (100, true), (8, true), (null, true) };
        const int cell = 150;
        using var sheet = new Bitmap(cases.Length * cell + 10, sizes.Length * cell + 10);
        using var g = Graphics.FromImage(sheet);
        g.Clear(Color.FromArgb(32, 32, 32));
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
        for (var row = 0; row < sizes.Length; row++)
            for (var col = 0; col < cases.Length; col++)
            {
                var face = TrayGlyph.Face(cases[col].Percent, false, IconStyle.Default, cases[col].IsWeek);
                using var icon = TrayGlyph.Draw(face, face, 1, sizes[row], IconStyle.Default);
                var big = sizes[row] * (96 / sizes[row]);
                g.DrawImage(icon, 10 + col * cell, 10 + row * cell, big, big);
                g.DrawImage(icon, 110 + col * cell, 10 + row * cell, sizes[row], sizes[row]);
            }
        sheet.Save(file);
    }

    private static void Frames(string folder, DateTimeOffset now)
    {
        Directory.CreateDirectory(folder);
        var style = IconStyle.Default;
        var steps = new[] { 0, 0.15, 0.3, 0.45, 0.6, 0.75, 1 };
        var cases = new[] { (37.0, 38.0), (39.0, 40.0), (74.0, 75.0), (91.0, 89.0), (99.0, 100.0) };
        const int zoom = 4, cell = 32 * zoom + 12;
        using (var sheet = new Bitmap(steps.Length * cell + 10, cases.Length * cell + 10))
        {
            using var g = Graphics.FromImage(sheet);
            g.Clear(Color.FromArgb(32, 32, 32));
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            for (var row = 0; row < cases.Length; row++)
                for (var col = 0; col < steps.Length; col++)
                {
                    using var icon = TrayGlyph.Draw(TrayGlyph.Face(cases[row].Item1, false, style), TrayGlyph.Face(cases[row].Item2, false, style),
                        Motion.Ease(steps[col]), 32, style);
                    g.DrawImage(icon, 10 + col * cell, 10 + row * cell, 32 * zoom, 32 * zoom);
                }
            sheet.Save(Path.Combine(folder, "icon-frames.png"));
        }

        var state = new UsageState();
        state.Apply(new UsageReading(UsageStatus.Ok, [new("Current session", 58, now.AddHours(2), null), new("Current week (all models)", 9, now.AddDays(3), null)], now));
        long clock = 0;
        using var panel = new UsagePanel(state, new AppSettings(null));
        panel.Clock = () => clock;
        panel.Retarget(false);
        state.Apply(new UsageReading(UsageStatus.Ok, [new("Current session", 82, now.AddHours(2), null), new("Current week (all models)", 11, now.AddDays(3), null)], now));
        panel.Retarget(true);
        using var probe = new Bitmap(1, 1);
        Size size;
        using (var pg = Graphics.FromImage(probe)) size = panel.Measure(pg, now);
        var times = new long[] { 0, 50, 100, 150, 250 };
        using var strip = new Bitmap(size.Width, size.Height * times.Length + 4 * (times.Length - 1));
        using (var sg = Graphics.FromImage(strip))
        {
            sg.Clear(Color.Gray);
            for (var i = 0; i < times.Length; i++)
            {
                clock = times[i];
                using var image = new Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                using (var ig = Graphics.FromImage(image)) panel.Render(ig, now, true, Theme.Dark);
                sg.DrawImageUnscaled(image, 0, i * (size.Height + 4));
            }
        }
        strip.Save(Path.Combine(folder, "panel-frames.png"));
    }

    private static void Capture(Form form, string file)
    {
        Application.DoEvents();
        using var image = new Bitmap(form.Width, form.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
        image.Save(file);
    }

    private static void Render(string file, UsageReading ok, DateTimeOffset now)
    {
        using var sheet = new Bitmap(1600, 780);
        using var g = Graphics.FromImage(sheet);
        g.Clear(Color.Gray);
        var y = 10;
        foreach (var size in new[] { 16, 24, 32 })
        {
            var x = 10;
            foreach (var p in new double?[] { 0, 7, 30, 76, 93, 100, null })
            {
                using var icon = TrayGlyph.Draw(p, false, size, IconStyle.Default);
                g.DrawImageUnscaled(icon, x, y);
                x += 40;
            }
            y += 40;
        }
        var good = new UsageState();
        good.Apply(new UsageReading(UsageStatus.Ok, [.. ok.Limits, new("Current week (Opus)", 76, now.AddDays(3), null), new("Current week (Example with a long name)", 92, now.AddDays(3), null)], now));
        var stale = new UsageState();
        stale.Apply(ok);
        stale.Apply(UsageReading.Failed(UsageStatus.NotLoggedIn, now));
        var left = 10;
        var top = 140;
        foreach (var (state, theme, zoom) in new[] { (good, Theme.Dark, 50), (good, Theme.Dark, 75), (good, Theme.Dark, 125), (stale, Theme.Light, 125), (good, Theme.Light, 150), (stale, Theme.Dark, 200) })
        {
            var settings = new AppSettings(null);
            settings.SetZoom(zoom);
            using var panel = new UsagePanel(state, settings);
            var measured = panel.Measure(g, now);
            // Same buffer as a double-buffered window, so the text matches the screen.
            using var image = new Bitmap(measured.Width, measured.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            using (var pg = Graphics.FromImage(image))
            using (var buffer = BufferedGraphicsManager.Current.Allocate(pg, new Rectangle(Point.Empty, measured)))
            {
                panel.Render(buffer.Graphics, now, true, theme);
                buffer.Render(pg);
            }
            if (left + measured.Width > sheet.Width) { left = 10; top += 300; }
            g.DrawImageUnscaled(image, left, top);
            left += measured.Width + 20;
        }
        sheet.Save(file);
    }
}

/// <summary>Answers every request with the same body, as GitHub would.</summary>
internal sealed class FakeHandler(Func<HttpRequestMessage, object> answer) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var body = answer(request);
        HttpContent content = body is byte[] b ? new ByteArrayContent(b) : new StringContent((string)body);
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = content });
    }
}
