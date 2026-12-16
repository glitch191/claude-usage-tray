using System.Text;

namespace ClaudeUsageTray;

/// <summary>
/// One line per event in a local text file, kept under 2 MB: past 1 MB it becomes log.old.txt.
/// Writing never stops the app.
/// </summary>
internal static class Log
{
    public const long MaxSize = 1024 * 1024;
    private const int MaxLine = 1000;
    private static readonly object Gate = new();
    private static readonly UTF8Encoding Utf8 = new(false);

    /// <summary>The log file, or null to write nothing.</summary>
    public static string? File { get; set; }

    public static string OldFile(string file) => Path.ChangeExtension(file, ".old.txt");

    public static string Line(DateTimeOffset at, string message)
    {
        var text = string.Join(' ', message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        if (text.Length > MaxLine) text = text[..(MaxLine - 1)] + "…";
        return $"{at:yyyy-MM-dd HH:mm:ss.fff zzz}  {text}";
    }

    public static void Write(string message)
    {
        if (File is not { } file) return;
        var line = Line(DateTimeOffset.Now, message) + Environment.NewLine;
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var info = new FileInfo(file);
                if (info.Exists && info.Length + Utf8.GetByteCount(line) > MaxSize) System.IO.File.Move(file, OldFile(file), true);
                System.IO.File.AppendAllText(file, line, Utf8);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A full disk or a locked file loses this line only.
            }
        }
    }
}
