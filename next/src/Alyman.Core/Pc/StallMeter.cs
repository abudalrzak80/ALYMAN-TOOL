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
        return "الكمبيوتر علّق " + N(s.Ms) + " ms · المعالج " + N(s.CpuPercent) + "% (اليمان منها " + N(s.OwnPercent) + "%) · الذاكرة الفاضية " + N(freeMb) + " MB · "
            + (activity.Length == 0 ? "اليمان ما كان عم يعمل شي" : "اليمان كان: " + activity);
    }
}
