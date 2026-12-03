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
        Console.WriteLine($"ÉCHEC {name} : attendu <{expected}>, obtenu <{actual}>");
    }

    private static string Json(string result, bool error = false) => JsonSerializer.Serialize(new { is_error = error, result });

    private const string Intro = "You are currently using your subscription to power your Claude Code usage\n\n";

    private const string Real = Intro
        + "Current session: 30% used · resets Dec 2, 11:30pm (America/Toronto)\n"
        + "Current week (all models): 15% used · resets Dec 7, 11pm (America/Toronto)\n\n"
        + "What's contributing to your limits usage?\nLast 7d · 524 requests · 9 sessions\n"
        + "  65% of your usage was at >150k context\n  Top skills: /plugin-authoring 63%";

    private const string LoggedOut = "Total cost:            $0.0000\nTotal duration (API):  0s\nUsage:                 0 input, 0 output";

    [STAThread]
    private static int Main(string[] args)
    {
        var now = DateTimeOffset.Parse("2026-12-02T19:40:00-05:00");
        var r = UsageParser.Parse(Json(Real), now);
        Is("statut", r.Status, UsageStatus.Ok);
        Is("nombre", r.Limits.Count, 2);
        Is("session", r.Session!.Percent, 30d);
        Is("semaine", r.Limits[1].ShortLabel, "Semaine");
        Is("reset 5 h", r.Session.ResetsAt!.Value.UtcDateTime, new DateTime(2026, 12, 3, 4, 30, 0));
        Is("reset semaine", r.Limits[1].ResetsAt!.Value.UtcDateTime, new DateTime(2026, 12, 8, 4, 0, 0));

        Is("non connecté", UsageParser.Parse(Json(LoggedOut), now).Status, UsageStatus.NotLoggedIn);
        Is("sans limites", UsageParser.Parse(Json(Intro), now).Status, UsageStatus.NoLimits);
        Is("inconnu", UsageParser.Parse(Json("bonjour"), now).Status, UsageStatus.UnknownFormat);
        Is("erreur CLI", UsageParser.Parse(Json("x", true), now).Status, UsageStatus.CliError);
        foreach (var bad in new[] { "", "{", "[]", "null", "{\"result\":3}" })
            Is($"JSON <{bad}>", UsageParser.Parse(bad, now).Status, UsageStatus.UnknownFormat);

        var week = UsageParser.Parse(Json("Current week (Opus): 7.5% used"), now);
        Is("modèle", week.Limits[0].ShortLabel, "Semaine (Opus)");
        Is("décimale", Format.Percent(week.Limits[0].Percent), "7,5\u00a0%");
        Is("session absente", week.Session is null, true);
        Is("changement d'année", UsageParser.ParseReset("Jan 2, 3am (America/Toronto)", DateTimeOffset.Parse("2026-12-30T12:00:00-05:00"))!.Value.Year, 2027);
        Is("heure seule", UsageParser.ParseReset("1am (America/Toronto)", now)!.Value.UtcDateTime, new DateTime(2026, 12, 3, 6, 0, 0));
        Is("fuseau inconnu", UsageParser.ParseReset("1am (Nulle/Part)", now).HasValue, false);
        Is("texte inconnu", UsageParser.ParseReset("demain", now).HasValue, false);

        var state = new UsageState();
        Is("départ", state.SessionPercent(now).HasValue, false);
        state.Apply(r);
        Is("infobulle", state.Tooltip(now), "5 h : 30\u00a0% · Semaine : 15\u00a0%");
        state.Apply(UsageReading.Failed(UsageStatus.Timeout, now));
        Is("valeur conservée", state.SessionPercent(now), 30d);
        Is("périmé", state.IsStale, true);
        Is("période passée", state.SessionPercent(now.AddHours(5)).HasValue, false);

        var tracker = new ThresholdTracker();
        UsageReading At(double p, DateTimeOffset reset) => new(UsageStatus.Ok, [new("Current session", p, reset, null)], now);
        var end = now.AddHours(4);
        Is("74", tracker.Check(At(74.9, end)).Count, 0);
        Is("75", tracker.Check(At(75, end)).Count, 1);
        Is("75 répété", tracker.Check(At(80, end)).Count, 0);
        Is("90", tracker.Check(At(90, end)).Single().Threshold, 90);
        Is("90 répété", tracker.Check(At(95, end)).Count, 0);
        Is("nouvelle période", tracker.Check(At(76, end.AddHours(5))).Count, 1);

        Environment.SetEnvironmentVariable("ANTHROPIC_BASE_URL", "x");
        Environment.SetEnvironmentVariable("CLAUDE_CODE_TEST", "x");
        var env = ClaudeCli.StartInfo("claude.exe").Environment;
        Is("environnement nettoyé", env.ContainsKey("ANTHROPIC_BASE_URL") || env.ContainsKey("CLAUDE_CODE_TEST"), false);

        using (var missing = new ClaudeCli(@"C:\absent\claude.exe", TimeSpan.FromSeconds(1)))
            Is("CLI introuvable", missing.ReadAsync().GetAwaiter().GetResult().Status, UsageStatus.CliNotFound);

        if (args is ["--live"])
            using (var cli = new ClaudeCli(null, TimeSpan.FromSeconds(30)))
            {
                var live = cli.ReadAsync().GetAwaiter().GetResult();
                Is("lecture réelle", live.Status, UsageStatus.Ok);
                foreach (var l in live.Limits) Console.WriteLine($"{l.LongLabel} : {Format.Percent(l.Percent)} ; {Format.Reset(l, DateTimeOffset.Now)}");
            }
        // Délai trop court pour le vrai CLI : il doit être arrêté.
        if (args is ["--live"])
            using (var cli = new ClaudeCli(null, TimeSpan.FromMilliseconds(50)))
                Is("délai dépassé", cli.ReadAsync().GetAwaiter().GetResult().Status, UsageStatus.Timeout);

        if (args is ["--render", var file]) Render(file, r, now);

        Console.WriteLine($"{_count - _failed}/{_count} réussis");
        return _failed == 0 ? 0 : 1;
    }

    private static void Render(string file, UsageReading ok, DateTimeOffset now)
    {
        using var sheet = new Bitmap(740, 520);
        using var g = Graphics.FromImage(sheet);
        g.Clear(Color.Gray);
        var y = 10;
        foreach (var size in new[] { 16, 24, 32 })
        {
            var x = 10;
            foreach (var p in new double?[] { 0, 7, 30, 76, 93, 100, null })
            {
                using var icon = TrayGlyph.Draw(p, false, size);
                g.DrawImageUnscaled(icon, x, y);
                x += 40;
            }
            y += 40;
        }
        var states = new[] { new UsageState(), new UsageState() };
        states[0].Apply(new UsageReading(UsageStatus.Ok, [.. ok.Limits, new("Current week (Opus)", 92, now.AddDays(3), null)], now));
        states[1].Apply(ok);
        states[1].Apply(UsageReading.Failed(UsageStatus.NotLoggedIn, now));
        for (var i = 0; i < 2; i++)
        {
            using var panel = new UsagePanel(states[i]);
            using var image = new Bitmap(340, 340);
            using var pg = Graphics.FromImage(image);
            panel.Render(pg, now, true, i == 0 ? Theme.Light : Theme.Dark);
            g.DrawImageUnscaled(image, 10 + i * 360, 140);
        }
        sheet.Save(file);
    }
}
