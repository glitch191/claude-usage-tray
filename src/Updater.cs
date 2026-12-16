using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace ClaudeUsageTray;

/// <summary>The release executable, with the SHA-256 that GitHub computed for it.</summary>
internal sealed record ReleaseAsset(string Name, Uri Url, string Sha256, long Size);

internal sealed record ReleaseInfo(string Tag, Version Version, ReleaseAsset Exe);

/// <summary>Installs newer releases of this app from its GitHub repository.</summary>
internal sealed class Updater(HttpMessageHandler? handler = null) : IDisposable
{
    public const string Repository = "glitch191/claude-usage-tray";
    private const long MaxSize = 200L * 1024 * 1024;
    private const string DownloadName = "claude-usage-tray.exe.download";
    private static readonly Uri Latest = new($"https://api.github.com/repos/{Repository}/releases/latest");
    private static readonly string DownloadPrefix = $"https://github.com/{Repository}/releases/download/";

    private readonly HttpClient _http = Create(handler);

    /// <summary>Version of the running app, as major.minor.patch.</summary>
    public static Version Current => Normalize(Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0));

    /// <summary>Only a published single-file executable can replace itself: a build output has its .dll beside it.</summary>
    public static bool CanInstall => Environment.ProcessPath is { } exe
        && Path.GetFileName(exe).Equals("claude-usage-tray.exe", StringComparison.OrdinalIgnoreCase)
        && !File.Exists(Path.ChangeExtension(exe, ".dll"));

    private static HttpClient Create(HttpMessageHandler? handler)
    {
        var http = handler is null ? new HttpClient() : new HttpClient(handler);
        http.Timeout = TimeSpan.FromMinutes(5);
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("claude-usage-tray", Current.ToString()));
        return http;
    }

    internal static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    /// <summary>"v1.2.3" or "1.2.3"; null for anything else, pre-releases included.</summary>
    internal static Version? ParseTag(string? tag)
    {
        if (tag is null) return null;
        var text = tag.StartsWith('v') ? tag[1..] : tag;
        return text.Count(c => c == '.') == 2 && Version.TryParse(text, out var v) ? Normalize(v) : null;
    }

    /// <summary>Null for a draft, a pre-release, or a release without a hashed executable from this repository.</summary>
    internal static ReleaseInfo? ParseRelease(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || IsTrue(root, "draft") || IsTrue(root, "prerelease")) return null;
            var tag = Text(root, "tag_name");
            if (ParseTag(tag) is not { } version
                || !root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;

            var name = $"claude-usage-tray-{tag}-windows.exe";
            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object || Text(asset, "name") != name) continue;
                var url = Text(asset, "browser_download_url");
                var digest = Text(asset, "digest");
                var size = asset.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out var n) ? n : 0;
                if (url is null || !url.StartsWith(DownloadPrefix, StringComparison.Ordinal)
                    || digest is not { Length: 71 } || !digest.StartsWith("sha256:", StringComparison.Ordinal)
                    || !digest[7..].All(Uri.IsHexDigit) || size is <= 0 or > MaxSize) return null;
                return new ReleaseInfo(tag!, version, new ReleaseAsset(name, new Uri(url), digest[7..].ToLowerInvariant(), size));
            }
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The latest release when it is newer than <paramref name="current"/>, else null.</summary>
    public async Task<ReleaseInfo?> CheckAsync(Version current, CancellationToken token)
        => await LatestAsync(token) is { } release && release.Version > Normalize(current) ? release : null;

    /// <summary>The latest release, or null when it has no executable that can be installed.</summary>
    public async Task<ReleaseInfo?> LatestAsync(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Latest);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await _http.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        return ParseRelease(await response.Content.ReadAsStringAsync(token));
    }

    /// <summary>Downloads into <paramref name="folder"/> and checks size and SHA-256; leaves no file behind on failure.</summary>
    public async Task<string> DownloadAsync(ReleaseAsset asset, string folder, CancellationToken token)
    {
        var file = Path.Combine(folder, DownloadName);
        try
        {
            using var response = await _http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await using (var source = await response.Content.ReadAsStreamAsync(token))
            await using (var target = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, token)) > 0)
                {
                    total += read;
                    if (total > asset.Size) throw new InvalidDataException("The download is larger than the release file.");
                    sha.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), token);
                }
                if (total != asset.Size) throw new InvalidDataException("The download is incomplete.");
                if (Convert.ToHexStringLower(sha.GetHashAndReset()) != asset.Sha256)
                    throw new InvalidDataException("The SHA-256 of the download does not match the release.");
            }
            return file;
        }
        catch
        {
            TryDelete(file);
            throw;
        }
    }

    /// <summary>Puts the download in place of the running executable under the same name, so the startup entry stays valid.</summary>
    public static void Swap(string current, string download)
    {
        var old = current + ".old";
        if (File.Exists(old)) File.Delete(old);
        // Windows lets a running executable be renamed, not overwritten.
        File.Move(current, old);
        try
        {
            File.Move(download, current);
        }
        catch
        {
            File.Move(old, current);
            throw;
        }
    }

    /// <summary>Removes what an earlier update left. The old executable stays until its process has exited.</summary>
    public static void CleanUp(string current)
    {
        TryDelete(current + ".old");
        TryDelete(Path.Combine(Path.GetDirectoryName(current)!, DownloadName));
    }

    internal static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Retried at the next check.
        }
    }

    private static string? Text(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool IsTrue(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public void Dispose() => _http.Dispose();
}
