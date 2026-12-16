using System.Runtime.InteropServices;

namespace ClaudeUsageTray;

/// <summary>Timing and blending shared by the panel bars and the tray icon.</summary>
internal static class Motion
{
    private const uint GetClientAreaAnimation = 0x1042;

    /// <summary>Milliseconds from an arbitrary start.</summary>
    public static long Now => Environment.TickCount64;

    /// <summary>False when "Animation effects" is off in the Windows settings.</summary>
    public static bool Enabled => !SystemParametersInfo(GetClientAreaAnimation, 0, out var on, 0) || on;

    /// <summary>Share of the duration elapsed, from 0 to 1.</summary>
    public static double Progress(long start, long now, int duration)
        => duration <= 0 ? 1 : Math.Clamp((now - start) / (double)duration, 0, 1);

    /// <summary>Fast start, slow end.</summary>
    public static double Ease(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return 1 - Math.Pow(1 - t, 3);
    }

    public static Color Mix(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        int Lerp(int x, int y) => (int)Math.Round(x + (y - x) * t);
        return Color.FromArgb(Lerp(a.A, b.A), Lerp(a.R, b.R), Lerp(a.G, b.G), Lerp(a.B, b.B));
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, [MarshalAs(UnmanagedType.Bool)] out bool value, uint winIni);
}

/// <summary>Bar values that glide to each new target.</summary>
internal sealed class BarMotion(int duration)
{
    private readonly Dictionary<string, (double From, double To, long Start)> _bars = [];

    public int Duration => duration;

    /// <summary>Starts a glide from the value shown now, or jumps when <paramref name="animate"/> is false.</summary>
    public void Set(string key, double target, long now, bool animate)
    {
        if (_bars.TryGetValue(key, out var bar) && bar.To == target) return;
        _bars[key] = animate && _bars.ContainsKey(key)
            ? (Value(key, target, now), target, now)
            : (target, target, now - duration);
    }

    /// <summary>The value to draw, and how far the glide is, eased, from 0 to 1.</summary>
    public (double Value, double From, double To, double T) State(string key, double target, long now)
    {
        if (!_bars.TryGetValue(key, out var bar)) return (target, target, target, 1);
        var t = Motion.Ease(Motion.Progress(bar.Start, now, duration));
        return (bar.From + (bar.To - bar.From) * t, bar.From, bar.To, t);
    }

    public double Value(string key, double target, long now) => State(key, target, now).Value;

    public bool IsRunning(long now) => _bars.Values.Any(b => Motion.Progress(b.Start, now, duration) < 1);
}
