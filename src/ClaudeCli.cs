using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace ClaudeUsageTray;

/// <summary>Runs /usage with the official CLI. Reads no credentials.</summary>
internal sealed class ClaudeCli(string? overridePath, TimeSpan timeout) : IDisposable
{
    private readonly CancellationTokenSource _closing = new();
    private Process? _running;

    public async Task<UsageReading> ReadAsync()
    {
        var exe = Locate();
        if (exe is null) return UsageReading.Failed(UsageStatus.CliNotFound, DateTimeOffset.Now);

        using var process = new Process { StartInfo = StartInfo(exe) };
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
        limit.CancelAfter(timeout);
        try
        {
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            await Task.WhenAll(output, errors, process.WaitForExitAsync(limit.Token));
            var text = await output;
            if (process.ExitCode == 0 || text.Length > 0) return UsageParser.Parse(text, DateTimeOffset.Now);
            var said = await errors;
            return UsageReading.Failed(UsageStatus.CliError, DateTimeOffset.Now,
                string.IsNullOrWhiteSpace(said) ? $"exit code {process.ExitCode}" : said);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            return UsageReading.Failed(UsageStatus.Timeout, DateTimeOffset.Now);
        }
        catch (IOException e)
        {
            Kill(process);
            return UsageReading.Failed(UsageStatus.CliError, DateTimeOffset.Now, e.Message);
        }
        finally
        {
            _running = null;
        }
    }

    internal string? Locate()
    {
        if (overridePath is not null) return File.Exists(overridePath) ? overridePath : null;
        var folders = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"),
        };
        folders.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Trim('"')).Where(Path.IsPathFullyQualified));
        return folders.Select(f => Path.Combine(f, "claude.exe")).FirstOrDefault(File.Exists);
    }

    internal static ProcessStartInfo StartInfo(string exe)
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
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "-p", "/usage", "--safe-mode", "--strict-mcp-config", "--no-session-persistence", "--output-format", "json" })
            info.ArgumentList.Add(a);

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
