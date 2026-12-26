namespace Alyman.Core.Updates;

/// <summary>
/// When the program looks for a new version by itself. Measured by the clock on the wall: a timer of several hours
/// stands still while the PC sleeps, and a PC that starts before its Wi-Fi is up used to wait hours for the next look.
/// </summary>
public static class UpdateSchedule
{
    /// <summary>Between two looks that both got an answer (a file of a few hundred bytes).</summary>
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);

    /// <summary>The window is opened: a look that is older than this is made again at once.</summary>
    public static readonly TimeSpan WhenOpened = TimeSpan.FromMinutes(10);

    private static readonly int[] Again = [1, 2, 5, 15, 30];

    /// <summary>How long to wait after this many looks in a row without an answer (no internet yet, a download that broke off).</summary>
    public static TimeSpan After(int failures) =>
        failures <= 0 || failures > Again.Length ? Every : TimeSpan.FromMinutes(Again[failures - 1]);

    /// <summary>Whether it is time. A clock that was set back since the last look (an empty battery) never makes it wait.</summary>
    public static bool IsDue(DateTimeOffset? last, DateTimeOffset now, TimeSpan wait) => last is not { } l || now < l || now - l >= wait;
}
