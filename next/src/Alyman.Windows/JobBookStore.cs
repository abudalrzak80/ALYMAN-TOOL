using System.Text;
using Alyman.Core.Reports;

namespace Alyman.Windows;

/// <summary>«سجل الزبائن» on this PC: Jobs\visits.json at the station (see <see cref="JobBook"/>).</summary>
public static class JobBookStore
{
    private static readonly object Gate = new();

    public static string Folder(string stationRoot) => Path.Combine(stationRoot, "Jobs");

    private static string FilePath(string stationRoot) => Path.Combine(Folder(stationRoot), JobBook.FileName);

    public static VisitFile Read(string stationRoot)
    {
        try { string p = FilePath(stationRoot); return File.Exists(p) ? JobBook.Parse(File.ReadAllText(p, Encoding.UTF8)) : VisitFile.Empty; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return VisitFile.Empty; }
    }

    /// <summary>Applies a change and saves it when something changed. Never throws on a disk problem (logged).</summary>
    public static VisitFile Change(string stationRoot, Func<VisitFile, VisitFile> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (Gate)
        {
            var before = Read(stationRoot);
            var after = change(before);
            if (ReferenceEquals(after, before)) return before;
            string json = JobBook.Serialize(after);
            if (json == JobBook.Serialize(before)) return before;
            try
            {
                string p = FilePath(stationRoot);
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                string tmp = p + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                File.Move(tmp, p, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Warn("سجل الزبائن: " + e.Message); }
            return after;
        }
    }

    /// <summary>A note on the visit of the phone with this instance ID or VID/PID key (null: the open visit).</summary>
    public static void Note(string stationRoot, string? instanceOrKey, string text)
    {
        string? key = instanceOrKey is null ? null : Alyman.Core.Devices.UsbLinkAdvice.PhoneKey(instanceOrKey.Contains('\\', StringComparison.Ordinal) && instanceOrKey.Count(c => c == '\\') >= 2 ? instanceOrKey : instanceOrKey + "\\x");
        Change(stationRoot, f => JobBook.Note(f, key, text, DateTime.Now));
    }
}
