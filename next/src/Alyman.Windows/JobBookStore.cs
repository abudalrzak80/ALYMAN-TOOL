using Alyman.Core.Reports;

namespace Alyman.Windows;

/// <summary>«سجل الزبائن» on this PC: Jobs\visits.json at the station (see <see cref="JobBook"/>).</summary>
public static class JobBookStore
{
    private static readonly ShopFile<VisitFile> Book = new("سجل الزبائن", s => Path.Combine(Folder(s), JobBook.FileName), JobBook.IsGood, JobBook.Parse, JobBook.Serialize);

    public static string Folder(string stationRoot) => Path.Combine(stationRoot, "Jobs");

    /// <summary>What happened to the log's file in this run; null when nothing did.</summary>
    public static string? Notice => Book.Notice;

    public static VisitFile Read(string stationRoot) => Book.Read(stationRoot);

    /// <summary>
    /// Applies a change and saves it when something changed. Never throws on a disk problem (logged): the log then stays
    /// as it was, and what the live list saw is written at its next look.
    /// </summary>
    public static VisitFile Change(string stationRoot, Func<VisitFile, VisitFile> change)
    {
        try { return Book.Change(stationRoot, change); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Warn("سجل الزبائن: " + e.Message); return Read(stationRoot); }
    }

    /// <summary>A change the technician made by hand: a disk problem is told on the screen, never swallowed.</summary>
    public static VisitFile ChangeByHand(string stationRoot, Func<VisitFile, VisitFile> change) => Book.Change(stationRoot, change);

    /// <summary>A note on the visit of the phone with this instance ID or VID/PID key (null: the open visit).</summary>
    public static void Note(string stationRoot, string? instanceOrKey, string text)
    {
        string? key = instanceOrKey is null ? null : Alyman.Core.Devices.UsbLinkAdvice.PhoneKey(instanceOrKey.Contains('\\', StringComparison.Ordinal) && instanceOrKey.Count(c => c == '\\') >= 2 ? instanceOrKey : instanceOrKey + "\\x");
        if (instanceOrKey is not null && key is null) return;        // a part of the PC itself, not a phone on the bench
        Change(stationRoot, f => JobBook.Note(f, key, text, DateTime.Now));
    }
}
