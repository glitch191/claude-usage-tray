using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace ClaudeUsageTray;

internal static class Program
{
    /// <summary>Diagnostic options: --cli path, --timeout seconds. --updated is added after an update.</summary>
    [STAThread]
    private static void Main(string[] args)
    {
        Log.File = Path.Combine(AppSettings.Folder, "log.txt");
        var updated = args.Contains("--updated");
        using var mutex = new Mutex(true, @"Local\claude-usage-tray", out var isFirst);
        if (!isFirst)
        {
            Log.Write("Another copy of the app is running: this one exits.");
            return;
        }
        Log.Write($"Started version {Updater.Current}{(updated ? " after an update" : "")} from {Environment.ProcessPath}.");

        var timeout = double.TryParse(Option(args, "--timeout"), CultureInfo.InvariantCulture, out var s) && s > 0
            ? TimeSpan.FromSeconds(s) : TimeSpan.FromSeconds(30);

        ApplicationConfiguration.Initialize();
        using var cli = new ClaudeCli(Option(args, "--cli"), timeout);
        using var updater = new Updater();
        using var context = new TrayContext(cli, new AppSettings(Path.Combine(AppSettings.Folder, "settings.json")),
            updater, updated);
        Application.Run(context);
        if (context.RestartPath is not { } path) return;

        // The new version needs the single-instance mutex.
        mutex.ReleaseMutex();
        var start = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! };
        foreach (var a in args.Where(a => a != "--updated")) start.ArgumentList.Add(a);
        start.ArgumentList.Add("--updated");
        try
        {
            using var process = Process.Start(start);
            Log.Write("Started the new version.");
        }
        catch (Win32Exception e)
        {
            // The new version starts at the next sign-in, or by hand.
            Log.Write($"Could not start the new version: {e.Message}");
        }
    }

    private static string? Option(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
