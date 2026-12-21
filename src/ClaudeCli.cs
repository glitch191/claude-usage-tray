using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace ClaudeUsageTray;

/// <summary>Asks the official CLI for the usage. Reads no credentials.</summary>
internal sealed class ClaudeCli(string? overridePath, TimeSpan timeout) : IDisposable
{
    private const string RequestId = "usage";
    private static readonly string[] Common = ["-p", "--safe-mode", "--strict-mcp-config", "--no-session-persistence"];
    private static readonly string[] DataArguments = [.. Common, "--input-format", "stream-json", "--output-format", "stream-json", "--verbose"];
    private static readonly string[] TextArguments = [.. Common, "--output-format", "json", "/usage"];

    // A CLI that ignores the data request must leave time for the text.
    private static readonly TimeSpan DataTimeout = TimeSpan.FromSeconds(15);

    private readonly CancellationTokenSource _closing = new();
    private Process? _running;

    /// <summary>Tries each installed CLI in turn: its data first, then its text.</summary>
    public async Task<UsageReading> ReadAsync()
    {
        UsageReading? failure = null;
        foreach (var exe in Locate())
        {
            var name = $"Claude Code {VersionOf(exe)}";
            var data = await RunAsync(exe, DataArguments, timeout < DataTimeout ? timeout : DataTimeout, AskDataAsync);
            if (data.Status == UsageStatus.Ok) return data with { Via = $"{name}, data" };
            if (_closing.IsCancellationRequested) return data;

            var text = await RunAsync(exe, TextArguments, timeout, ReadTextAsync);
            text = text with { Via = $"{name}, text because data gave {data.Status}" };
            // Every CLI shares the same sign-in.
            if (text.Status is UsageStatus.Ok or UsageStatus.NotLoggedIn || _closing.IsCancellationRequested) return text;
            failure ??= text;
        }
        return failure ?? UsageReading.Failed(UsageStatus.CliNotFound, DateTimeOffset.Now);
    }

    private async Task<UsageReading> RunAsync(string exe, string[] arguments, TimeSpan time,
        Func<Process, CancellationToken, Task<UsageReading>> read)
    {
        using var process = new Process { StartInfo = StartInfo(exe, arguments) };
        try
        {
            process.Start();
        }
        catch (Win32Exception e)
        {
            return UsageReading.Failed(UsageStatus.CliError, DateTimeOffset.Now, e.Message);
        }

        _running = process;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        limit.CancelAfter(time);
        try
        {
            return await read(process, limit.Token);
        }
        catch (OperationCanceledException)
        {
            return UsageReading.Failed(UsageStatus.Timeout, DateTimeOffset.Now);
        }
        catch (IOException e)
        {
            return UsageReading.Failed(UsageStatus.CliError, DateTimeOffset.Now, e.Message);
        }
        finally
        {
            _running = null;
            Kill(process);
        }
    }

    /// <summary>Sends the get_usage control request, which calls no model.</summary>
    private static async Task<UsageReading> AskDataAsync(Process process, CancellationToken token)
    {
        var errors = process.StandardError.ReadToEndAsync(token);
        var request = JsonSerializer.Serialize(new { type = "control_request", request_id = RequestId, request = new { subtype = "get_usage" } });
        await process.StandardInput.WriteLineAsync(request.AsMemory(), token);
        await process.StandardInput.FlushAsync(token);
        while (await process.StandardOutput.ReadLineAsync(token) is { } line)
        {
            if (UsageParser.ParseData(line, RequestId, DateTimeOffset.Now) is not { } reading) continue;
            process.StandardInput.Close();
            // Let it end by itself; RunAsync stops it otherwise.
            using var end = CancellationTokenSource.CreateLinkedTokenSource(token);
            end.CancelAfter(TimeSpan.FromSeconds(3));
            try { await process.WaitForExitAsync(end.Token); }
            catch (OperationCanceledException) { }
            return reading;
        }
        return UsageReading.Failed(UsageStatus.CliError, DateTimeOffset.Now, await errors);
    }

    private static async Task<UsageReading> ReadTextAsync(Process process, CancellationToken token)
    {
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync(token);
        var errors = process.StandardError.ReadToEndAsync(token);
        await Task.WhenAll(output, errors, process.WaitForExitAsync(token));
        var text = await output;
        if (process.ExitCode == 0 || text.Length > 0) return UsageParser.Parse(text, DateTimeOffset.Now);
        var said = await errors;
        return UsageReading.Failed(UsageStatus.CliError, DateTimeOffset.Now,
            string.IsNullOrWhiteSpace(said) ? $"exit code {process.ExitCode}" : said);
    }

    /// <summary>The installed CLI, then the one inside the Claude desktop app.</summary>
    private IEnumerable<string> Locate()
    {
        if (overridePath is not null) return File.Exists(overridePath) ? [overridePath] : [];
        var folders = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"),
        };
        folders.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Trim('"')).Where(Path.IsPathFullyQualified));
        var installed = folders.Select(f => Path.Combine(f, "claude.exe")).FirstOrDefault(File.Exists);
        var bundled = Bundled(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        return new[] { installed, bundled }.OfType<string>();
    }

    /// <summary>Newest claude.exe that the desktop app downloaded: claude-code\version\[build\]claude.exe.</summary>
    internal static string? Bundled(string local, string roaming)
    {
        try
        {
            var roots = Folders(Path.Combine(local, "Claude-Data")).Append(Path.Combine(roaming, "Claude"))
                .Concat(Folders(Path.Combine(local, "Packages"), "Claude_*").Select(p => Path.Combine(p, "LocalCache", "Roaming", "Claude")));
            return roots.SelectMany(r => Folders(Path.Combine(r, "claude-code")))
                .Select(f => (Folder: f, Version: Version.TryParse(Path.GetFileName(f), out var v) ? v : null))
                .Where(x => x.Version is not null).OrderByDescending(x => x.Version)
                .SelectMany(x => Folders(x.Folder).Prepend(x.Folder))
                .Select(f => Path.Combine(f, "claude.exe")).FirstOrDefault(File.Exists);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string[] Folders(string path, string pattern = "*")
        => Directory.Exists(path) ? Directory.GetDirectories(path, pattern) : [];

    private static string VersionOf(string exe)
    {
        var info = FileVersionInfo.GetVersionInfo(exe);
        return $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}";
    }

    internal static ProcessStartInfo StartInfo(string exe, params string[] arguments)
    {
        var work = AppSettings.Folder;
        Directory.CreateDirectory(work);
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = work,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in arguments) info.ArgumentList.Add(a);

        // Variables from a parent Claude session would redirect the sign-in.
        foreach (var name in info.Environment.Keys.ToList())
            if ((name.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) && !name.Equals("CLAUDE_CONFIG_DIR", StringComparison.OrdinalIgnoreCase))
                || name.StartsWith("ANTHROPIC", StringComparison.OrdinalIgnoreCase))
                info.Environment.Remove(name);
        return info;
    }

    private static void Kill(Process process)
    {
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }

    public void Dispose()
    {
        var running = _running;
        _closing.Cancel();
        if (running is not null) Kill(running);
    }
}
