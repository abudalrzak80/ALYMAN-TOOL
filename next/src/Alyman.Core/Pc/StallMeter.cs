using System.Globalization;

namespace Alyman.Core.Pc;

/// <summary>One look at the clock and the processor, taken a few times a second.</summary>
/// <param name="Ms">A clock that stops while the PC sleeps, in milliseconds.</param>
/// <param name="BusyMs">Processor time used by the whole PC since start, all cores together.</param>
/// <param name="TotalMs">Processor time that has passed since start, all cores together.</param>
/// <param name="OwnMs">Processor time ALYMAN itself used since start.</param>
public readonly record struct StallSample(long Ms, long BusyMs, long TotalMs, long OwnMs);

/// <summary>The whole PC (or its processor) held everything up for <paramref name="Ms"/>.</summary>
public sealed record Stall(long Ms, int CpuPercent, int OwnPercent);

/// <summary>
/// Finds the moments when the whole PC hangs: a thread that asks to wake in a quarter of a second and is woken much
/// later was held up like every other program. Pure arithmetic on samples, so it is tested without a slow PC.
/// </summary>
public sealed class StallMeter(int periodMs, int limitMs)
{
    private StallSample? _last;

    public Stall? Take(StallSample s)
    {
        var last = _last;
        _last = s;
        if (last is not { } b) return null;
        long late = s.Ms - b.Ms - periodMs;
        if (late < limitMs) return null;
        long total = Math.Max(1, s.TotalMs - b.TotalMs);
        return new Stall(late, (int)Math.Clamp(100 * (s.BusyMs - b.BusyMs) / total, 0, 100), (int)Math.Clamp(100 * (s.OwnMs - b.OwnMs) / total, 0, 100));
    }

    /// <summary>The log line: how long, how busy the processor was, how much of it was ALYMAN, free memory, and what ALYMAN was doing.</summary>
    public static string Words(Stall s, long freeMb, string activity)
    {
        ArgumentNullException.ThrowIfNull(s);
        static string N(long n) => n.ToString(CultureInfo.InvariantCulture);
        return Mark + N(s.Ms) + " ms · المعالج " + N(s.CpuPercent) + "% (اليمان منها " + N(s.OwnPercent) + "%) · الذاكرة الفاضية " + N(freeMb) + " MB · "
            + (activity.Length == 0 ? "اليمان ما كان عم يعمل شي" : Working + activity);
    }

    private const string Mark = "الكمبيوتر علّق ", Working = "اليمان كان: ";

    /// <summary>This log text says that the PC hung.</summary>
    public static bool IsStall(string text) => text.Contains(Mark, StringComparison.Ordinal);

    /// <summary>The stalls written in a log: how many, the longest, and during how many of them ALYMAN was doing something.</summary>
    public static (int Count, long WorstMs, int WhileWorking) Count(IEnumerable<string> logLines)
    {
        ArgumentNullException.ThrowIfNull(logLines);
        int count = 0, working = 0;
        long worst = 0;
        foreach (string line in logLines)
        {
            int at = line.IndexOf(Mark, StringComparison.Ordinal);
            if (at < 0) continue;
            int from = at + Mark.Length, to = from;
            while (to < line.Length && char.IsAsciiDigit(line[to])) to++;
            if (!long.TryParse(line.AsSpan(from, to - from), NumberStyles.None, CultureInfo.InvariantCulture, out long ms)) continue;
            count++;
            worst = Math.Max(worst, ms);
            if (line.Contains(Working, StringComparison.Ordinal)) working++;
        }
        return (count, worst, working);
    }
}
