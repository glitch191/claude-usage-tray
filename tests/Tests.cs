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

        UpdaterTests();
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
