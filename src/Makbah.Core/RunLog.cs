using System.Diagnostics;

namespace Makbah;

/// <summary>What happened, in order, with real times. The report page replays exactly this list.</summary>
public sealed class RunLog
{
    public sealed record Line(double Ms, DateTime Utc, string What, string? File, string? Who);
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly List<Line> _lines = [];
    public event Action<Line>? Added;

    public void Add(string what, string? file = null, string? who = null)
    {
        var l = new Line(_clock.Elapsed.TotalMilliseconds, DateTime.UtcNow, what, file, who);
        lock (_lines) _lines.Add(l);
        Added?.Invoke(l);
    }
    public List<Line> Lines { get { lock (_lines) return [.. _lines]; } }
}
