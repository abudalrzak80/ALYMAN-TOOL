using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Alyman.Core.Pc;

/// <summary>The weekly copy as the program remembers it (settings.json).</summary>
/// <param name="Id">The mark in the copy's own folder: the disk is known by it, whatever letter it gets.</param>
/// <param name="Disk">What the disk is called on the screen while it is not connected.</param>
/// <param name="Here">The Windows it was chosen on. After a format, or on another PC, a new copy begins beside the old one.</param>
/// <param name="At">When the last copy that was read back ended (UTC).</param>
/// <param name="Tried">When it was last tried and could not end (UTC).</param>
/// <param name="Problem">Why it did not go as it should; empty when all is well.</param>
/// <param name="Told">When the technician was last reminded (UTC).</param>
public sealed record BackupChoice(string Id, string Disk, string Here, DateTime Chosen, bool On = true, DateTime? At = null, int Files = 0, long Bytes = 0,
    string Problem = "", DateTime? Tried = null, DateTime? Told = null);

/// <summary>backup.json in the copy's folder: whose it is and whether it ever was whole.</summary>
/// <param name="Finished">When it last was whole and read back (UTC); null when it never was.</param>
public sealed record BackupInfo(int Version, string Id, string Machine, string Here, string Windows, string AppVersion, DateTime Started, DateTime? Finished, int Files, long Bytes);

/// <summary>A copy that lies on a disk now.</summary>
/// <param name="Mine">Of this very Windows.</param>
/// <param name="Weekly">The one the program goes on with every week.</param>
public sealed record BackupFound(string Folder, string Machine, DateTime? Finished, int Files, long Bytes, bool Mine, bool Weekly);

/// <summary>One file of the copy.</summary>
/// <param name="Written">The date its original had (ticks, UTC): another one means it changed.</param>
public sealed record BackupFile(string Sha256, long Bytes, long Written, string Path);

/// <summary>One file of the station.</summary>
public sealed record StationFile(string Path, long Bytes, long Written);

/// <param name="Write">New or changed since the last copy.</param>
/// <param name="Keep">Lie in the copy as they should.</param>
/// <param name="Gone">Lie in the copy, and are no more at the station.</param>
public sealed record BackupPlan(IReadOnlyList<StationFile> Write, IReadOnlyList<BackupFile> Keep, IReadOnlyList<string> Gone);

public enum BackupLevel { None, Off, Good, Warn, Bad }

/// <summary>One sentence about the weekly copy, and whether it needs a hand.</summary>
public sealed record BackupState(BackupLevel Level, string Title, string Words)
{
    /// <summary>What it is about, without the days that pass: put off by the technician, it stays away until it is about something else.</summary>
    public string About { get; init; } = Title;
}

/// <summary>
/// «نسخة المحل الأسبوعية»: once a week the station (customers' log, vault, drivers, tools, reports) goes to another disk by
/// itself, only what changed, and all of it is read back. What a new copy replaces or drops is kept for eight weeks.
/// The rules are here, with an explicit clock; the disk is Alyman.Windows' business.
/// </summary>
public static partial class ShopBackup
{
    public const string FolderPrefix = "ALYMAN-Backup_";
    public const string DataFolder = "Data";
    public const string OldFolder = "Old";
    public const string InfoName = "backup.json";
    public const string ListName = "backup-files.txt";
    public const string ReadmeName = "READ-ME.txt";
    /// <summary>A file on its way: it takes its place only once it was read back.</summary>
    public const string PartSuffix = ".alyman-part";

    public static readonly TimeSpan Every = TimeSpan.FromDays(7);
    /// <summary>Older than this the technician is reminded: the disk was not there when it was needed.</summary>
    public static readonly TimeSpan Late = TimeSpan.FromDays(14);
    /// <summary>What went wrong is tried again after a day, not every minute.</summary>
    public static readonly TimeSpan Again = TimeSpan.FromDays(1);
    public static readonly TimeSpan TellEvery = TimeSpan.FromDays(3);

    /// <summary>Earlier versions kept at least, one folder for each copy that replaced something…</summary>
    public const int KeepOld = 8;
    /// <summary>…and all of them for this long: many copies by hand on one day never push out those of the weeks before.</summary>
    public static readonly TimeSpan OldLives = TimeSpan.FromDays(7 * KeepOld);

    // ---------- when ----------

    public static bool IsDue(BackupChoice? c, DateTime now)
    {
        if (c is not { On: true }) return false;
        if (c.Problem.Length > 0 && c.Tried is { } t && t <= now && now - t < Again) return false;
        // a date that is still to come: the clock was wrong then or is now
        return c.Problem.Length > 0 || c.At is not { } at || at > now || now - at >= Every;
    }

    /// <summary>The last whole copy is too old (or there never was one, days after the disk was chosen).</summary>
    public static bool IsLate(BackupChoice c, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(c);
        return c.At is { } at ? now - at >= Late : now - c.Chosen >= TellEvery;
    }

    /// <summary>What to tell beside the clock now; null when there is nothing to tell, or it was told in the last days.</summary>
    /// <param name="there">The disk is connected.</param>
    public static string? Reminder(BackupChoice? c, DateTime now, bool there)
    {
        if (c is not { On: true } || c.Told is { } told && told <= now && now - told < TellEvery) return null;
        var s = Judge(c, now, there);
        return s.Level is BackupLevel.Warn or BackupLevel.Bad ? s.Words : null;
    }

    public static BackupState Judge(BackupChoice? c, DateTime now, bool there)
    {
        if (c is null) return new BackupState(BackupLevel.None, "بيانات المحل ما إلها نسخة", "سجل الزبائن والخزنة موجودين على قرص واحد بس. وصّل هارد خارجي أو فلاشة واختارها مرة وحدة، والباقي بيصير لحاله كل أسبوع");
        string last = c.At is { } at ? "آخر نسخة " + Ago(now - at) : "لسّا ما انعملت ولا نسخة كاملة";
        if (!c.On) return new BackupState(BackupLevel.Off, "النسخة الأسبوعية مطفية", last + ". ما رح تنعمل نسخة لحالها لحتى تشغّلها");
        if (c.Problem.Length > 0) return new BackupState(BackupLevel.Bad, "النسخة الأسبوعية بدها إيدك", c.Problem + ". " + last) { About = c.Problem };
        if (IsLate(c, now)) return new BackupState(BackupLevel.Warn, "النسخة الأسبوعية تأخّرت", last + (there ? ". رح تنعمل لحالها أول ما يفضى الكمبيوتر" : ". وصّل القرص «" + c.Disk + "» وبتنعمل لحالها"));
        if (c.At is null) return new BackupState(BackupLevel.Warn, "النسخة الأولى لسّا ما خلصت", there ? "بتنعمل لحالها بعد شوي، أو اكبس «انسخ هلّق»" : "وصّل القرص «" + c.Disk + "» وبتنعمل لحالها");
        return new BackupState(BackupLevel.Good, "بيانات المحل محميّة", last + " · " + c.Files.ToString(CultureInfo.InvariantCulture) + " ملف (" + FormatPlan.Size(c.Bytes) + "). كل ملف انقرا من القرص وطلع سليم");
    }

    private static string Ago(TimeSpan t) => (int)Math.Max(0, t.TotalDays) switch
    {
        0 => "اليوم", 1 => "مبارح", 2 => "من يومين", <= 10 and var d => "من " + d.ToString(CultureInfo.InvariantCulture) + " أيام", var d => "من " + d.ToString(CultureInfo.InvariantCulture) + " يوم",
    };

    // ---------- what ----------

    /// <summary>Whether a file of the station goes along at all.</summary>
    public static bool Takes(string rel)
    {
        ArgumentNullException.ThrowIfNull(rel);
        // a file that is being put in place this very moment (SafeFile), or was left by a copy that was cut off
        return KitRules.IsInside(rel) && !rel.EndsWith(".json.tmp", StringComparison.OrdinalIgnoreCase) && !rel.EndsWith(PartSuffix, StringComparison.OrdinalIgnoreCase)
            && !rel.Contains("private-key", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDaily(string rel) => rel.StartsWith(@"Backups\Data\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Files whose earlier versions are of no use: they are copies themselves, or change with every run.</summary>
    public static bool KeepsOld(string rel)
    {
        ArgumentNullException.ThrowIfNull(rel);
        return !IsDaily(rel) && !rel.StartsWith(@"logs\", StringComparison.OrdinalIgnoreCase) && !rel.Equals("settings.json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What there is to do. A file in the copy counts only when it is on its list and lies there with its size.</summary>
    /// <param name="lying">The files that lie in the copy, with their sizes.</param>
    /// <param name="unseen">Folders of the station that could not be looked into: what the copy has of them stays.</param>
    public static BackupPlan Compare(IReadOnlyList<StationFile> now, IReadOnlyList<BackupFile> had, IReadOnlyDictionary<string, long> lying, IReadOnlyCollection<string>? unseen = null)
    {
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(had);
        ArgumentNullException.ThrowIfNull(lying);
        var known = new Dictionary<string, BackupFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in had) known[f.Path] = f;
        var sizes = new Dictionary<string, long>(lying, StringComparer.OrdinalIgnoreCase);
        var write = new List<StationFile>();
        var keep = new List<BackupFile>();
        var here = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in now)
        {
            if (!here.Add(f.Path)) continue;
            if (known.TryGetValue(f.Path, out var k) && k.Bytes == f.Bytes && k.Written == f.Written && sizes.TryGetValue(f.Path, out long size) && size == f.Bytes) keep.Add(k);
            else write.Add(f);
        }
        bool Unseen(string path) => (unseen ?? []).Any(d => path.StartsWith(d.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
        var gone = new List<string>();
        foreach (var (path, size) in sizes)
        {
            if (here.Contains(path)) continue;
            if (!Unseen(path)) gone.Add(path);
            else if (known.TryGetValue(path, out var k) && k.Bytes == size) keep.Add(k);
        }
        gone.Sort(StringComparer.OrdinalIgnoreCase);
        return new BackupPlan(write, keep, gone);
    }

    // ---------- names ----------

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}_\d{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex OldStamp();

    public static string OldName(DateTime at) => at.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture);

    /// <summary>The earlier versions that may go, the oldest first: beyond the newest <paramref name="keep"/>, and from before a date. Only folders with a name this program gives.</summary>
    public static IReadOnlyList<string> OldToDrop(IEnumerable<string> names, int keep, DateTime before) =>
        (names ?? []).Where(n => OldStamp().IsMatch(n)).OrderByDescending(n => n, StringComparer.Ordinal).Skip(Math.Max(0, keep))
            .Where(n => string.CompareOrdinal(n, OldName(before)) < 0).Reverse().ToList();

    /// <summary>The folder of a new copy on a disk: "ALYMAN-Backup_SHOP", and _2, _3… beside the ones that are there already.</summary>
    public static string NewFolder(string machine, Func<string, bool> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        string name = FolderPrefix + KitRules.SafeName(machine).Replace(' ', '-');
        if (!taken(name)) return name;
        for (int n = 2; ; n++)
            if (name + "_" + n.ToString(CultureInfo.InvariantCulture) is var next && !taken(next)) return next;
    }

    // ---------- the list ----------

    public static string WriteList(IEnumerable<BackupFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var sb = new StringBuilder();
        sb.AppendLine("# ALYMAN weekly copy: SHA-256, size, date (ticks, UTC), file");
        foreach (var f in files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
            sb.Append(f.Sha256).Append('\t').Append(f.Bytes.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(f.Written.ToString(CultureInfo.InvariantCulture)).Append('\t').AppendLine(f.Path);
        return sb.ToString();
    }

    /// <summary>A line that is not one of ours is left out; a path that leads out of the copy never comes back.</summary>
    public static IReadOnlyList<BackupFile> ReadList(string? text)
    {
        var list = new List<BackupFile>();
        foreach (var line in (text ?? string.Empty).Split('\n'))
        {
            string[] p = line.TrimEnd('\r').Split('\t');
            if (p.Length != 4 || p[0].Length != 64 || !p[0].All(char.IsAsciiHexDigit) || !KitRules.IsInside(p[3])) continue;
            if (!long.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out long size) || !long.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out long written)) continue;
            list.Add(new BackupFile(p[0].ToUpperInvariant(), size, written, p[3]));
        }
        return list;
    }

    // ---------- the way back ----------

    /// <summary>How a file of the copy goes back to the station.</summary>
    public enum Way
    {
        /// <summary>It takes its place; a different file that is there is kept aside.</summary>
        Put,
        /// <summary>Only when there is none.</summary>
        IfMissing,
        /// <summary>One of the station's lists: what is missing here is added to it, nothing here is lost.</summary>
        Join,
        /// <summary>It belongs to the Windows and the disk it was made on.</summary>
        Leave,
    }

    public const string VisitsPath = @"Jobs\visits.json", ToolsPath = @"Tools\shop-tools.json", GuardPath = @"Drivers\driver-guard.json", VaultPath = @"Drivers\Vault\vault.json";

    /// <param name="sameWindows">The copy was made on this very Windows.</param>
    public static Way WayBack(string rel, bool sameWindows)
    {
        ArgumentNullException.ThrowIfNull(rel);
        bool Is(string p) => rel.Equals(p, StringComparison.OrdinalIgnoreCase);
        if (Is("settings.json")) return Way.Leave;
        if (Is(GuardPath)) return sameWindows ? Way.Join : Way.Leave;      // it names the drivers by the numbers they had in that Windows
        if (Is(VisitsPath) || Is(ToolsPath) || Is(VaultPath)) return Way.Join;
        return IsDaily(rel) || rel.StartsWith(@"logs\", StringComparison.OrdinalIgnoreCase) ? Way.IfMissing : Way.Put;
    }

    // ---------- the text in the folder ----------

    public static string Readme(string machine) => string.Join("\r\n", new[]
    {
        "نسخة محل اليمان للاتصالات الأسبوعية (من الكمبيوتر " + machine + ")",
        "",
        "برنامج ALYMAN بيعمل هالنسخة لحاله. لا تغيّر شي بهالمجلد ولا تنقله من مكانه.",
        "",
        "شو فيها:",
        "  Data : بيانات المحل متل ما هي هلّق (سجل الزبائن، خزنة التعاريف، التعاريف، قائمة الأدوات، التقارير)",
        "  Old  : النسخ الأقدم من كل ملف تغيّر أو انمسح (آخر " + KeepOld.ToString(CultureInfo.InvariantCulture) + " أسابيع)",
        "",
        "كيف ترجع:",
        "  1. نزّل البرنامج: https://github.com/abudalrzak80/alyman-updates/releases/latest/download/ALYMAN.exe",
        "     وحطّه بمجلد C:\\ALYMAN وشغّله",
        "  2. وصّل هالقرص، وافتح «نسخة المحل» واكبس «رجّع»",
        "",
        "انتبه: سجل الزبائن فيه أسماء زباين. خلّي هالقرص بمكان أمين.",
        "",
    });
}
