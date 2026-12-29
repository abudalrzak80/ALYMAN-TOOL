using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Alyman.Core;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>
/// «نسخة المحل الأسبوعية» on the disk that was chosen for it: a mirror of the station in Data, what it replaced in Old.
/// Each file is written beside its place, read back from the disk and only then put there, so a copy that is cut off at
/// any moment (a flashing tool, a job, a cable, the power) leaves whole files only, and the next run goes on from there.
/// A disk is never taken by itself: a repair shop has its customers' disks connected too.
/// </summary>
public static partial class ShopBackupStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly SemaphoreSlim One = new(1, 1);
    private static IReadOnlyList<BackupFound> _found = [];

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>The copies of the last look: the page names a copy only out of these.</summary>
    public static IReadOnlyList<BackupFound> LastFound => Volatile.Read(ref _found);

    // ---------- the choice ----------

    public static BackupChoice? Choice(string stationRoot) => AppSettings.Read(stationRoot).Weekly is { Id.Length: > 0 } c
        ? c with { Disk = c.Disk ?? string.Empty, Here = c.Here ?? string.Empty, Problem = c.Problem ?? string.Empty } : null;

    /// <summary>Changes the choice that is there, unless another disk was chosen meanwhile.</summary>
    public static void Change(string stationRoot, string id, Func<BackupChoice, BackupChoice> change) =>
        AppSettings.Change(stationRoot, s => s.Weekly is { } w && w.Id == id ? s with { Weekly = change(w) } : s);

    /// <summary>The drives a copy can go to: never the one Windows or the station is on, and one on the same disk is marked.</summary>
    public static IReadOnlyList<KitTarget> Targets(string stationRoot) => ShopKitStore.KitTargets(stationRoot);

    public static string NameOf(KitTarget t)
    {
        ArgumentNullException.ThrowIfNull(t);
        // the marks keep "(E:)" in one piece inside an Arabic sentence
        return (t.Label.Length > 0 ? t.Label : t.Kind == "usb" ? "فلاشة" : "هارد") + " \u200E(" + t.Root[..2] + ")\u200E";
    }

    /// <summary>Takes a drive for the weekly copy and marks it. Null when that worked, else why it did not.</summary>
    public static string? Choose(string stationRoot, string driveRoot)
    {
        var target = Targets(stationRoot).FirstOrDefault(t => t.Root.Equals(driveRoot, StringComparison.OrdinalIgnoreCase));
        if (target is null) return "القرص مش موجود أو مش جاهز: وصّله وحدّث القائمة";
        if (target.SameDisk) return "هالقسم من نفس القرص يلي عليه المحل: إذا خرب القرص بيروحوا الاتنين سوا. وصّل هارد أو فلاشة";
        try
        {
            string here = ShopKitStore.Here();
            // the copy this very Windows began there goes on; one of another PC, or from before a format, is left as it is
            var (folder, info) = Folders(target.Root).FirstOrDefault(f => f.Info.Here.Equals(here, StringComparison.OrdinalIgnoreCase));
            info ??= Begin(target.Root, out folder);
            AppSettings.Change(stationRoot, s => s with { Weekly = new BackupChoice(info.Id, NameOf(target), here, DateTime.UtcNow, At: info.Finished, Files: info.Files, Bytes: info.Bytes) });
            AppLog.Info("نسخة المحل: القرص " + NameOf(target) + " ← " + folder);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "ما قدرت أكتب على هالقرص: " + e.Message; }
    }

    // ---------- the folders ----------

    internal static BackupInfo? Info(string folder)
    {
        try
        {
            return JsonSerializer.Deserialize<BackupInfo>(File.ReadAllText(Path.Combine(folder, ShopBackup.InfoName)), Json) is { Id.Length: > 0 } i
                ? i with { Machine = i.Machine ?? string.Empty, Here = i.Here ?? string.Empty, Windows = i.Windows ?? string.Empty, AppVersion = i.AppVersion ?? string.Empty } : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return null; }
    }

    private static void Write(string folder, BackupInfo info) => SafeFile.Put(Path.Combine(folder, ShopBackup.InfoName), JsonSerializer.Serialize(info, Json));

    private static List<(string Folder, BackupInfo Info)> Folders(string driveRoot)
    {
        var list = new List<(string, BackupInfo)>();
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(driveRoot, ShopBackup.FolderPrefix + "*"))
                if (Info(dir) is { } i) list.Add((dir, i));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return list;
    }

    internal static BackupInfo Begin(string driveRoot, out string folder)
    {
        folder = Path.Combine(driveRoot, ShopBackup.NewFolder(Environment.MachineName, n => Path.Exists(Path.Combine(driveRoot, n))));
        Directory.CreateDirectory(Path.Combine(folder, ShopBackup.DataFolder));
        File.WriteAllText(Path.Combine(folder, ShopBackup.ReadmeName), ShopBackup.Readme(Environment.MachineName), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var info = new BackupInfo(1, Guid.NewGuid().ToString("N"), Environment.MachineName, ShopKitStore.Here(), ShopKitStore.WindowsName(), ShopKitStore.AppVersion(), DateTime.UtcNow, null, 0, 0);
        Write(folder, info);
        return info;
    }

    /// <summary>Where the chosen copy lies now, on whatever letter; null while its disk is not connected.</summary>
    public static string? Find(BackupChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        var all = ShopKitStore.Targets().SelectMany(t => Folders(t.Root)).Where(f => f.Info.Id == choice.Id).ToList();
        return all.Count == 0 ? null : all.OrderByDescending(f => f.Info.Here.Equals(choice.Here, StringComparison.OrdinalIgnoreCase)).First().Folder;
    }

    public static IReadOnlyList<BackupFound> Copies(string stationRoot)
    {
        string here = ShopKitStore.Here(), mine = Choice(stationRoot)?.Id ?? string.Empty;
        var list = ShopKitStore.Targets().SelectMany(t => Folders(t.Root)).Where(f => f.Info.Files > 0 || File.Exists(Path.Combine(f.Folder, ShopBackup.ListName)))
            .Select(f => new BackupFound(f.Folder, f.Info.Machine, f.Info.Finished, f.Info.Files, f.Info.Bytes, f.Info.Here.Equals(here, StringComparison.OrdinalIgnoreCase), f.Info.Id == mine))
            .OrderByDescending(f => f.Finished ?? DateTime.MinValue).ToList();
        Volatile.Write(ref _found, list);
        return list;
    }

    /// <summary>How much a whole copy takes.</summary>
    public static long SizeOf(string stationRoot) => Look(stationRoot, CancellationToken.None).Now.Sum(f => f.Bytes);

    public static BackupState State(string stationRoot)
    {
        var c = Choice(stationRoot);
        return ShopBackup.Judge(c, DateTime.UtcNow, c is not null && Find(c) is not null);
    }

    // ---------- one run ----------

    /// <summary>One weekly copy. A cancelled one is no failure: what it wrote stays, and the next run goes on.</summary>
    /// <param name="behind">By itself, behind the technician's back: it gets the disks only when nobody else wants them.</param>
    public static async Task<JobResult> RunAsync(string stationRoot, IJobLog log, CancellationToken ct, bool behind = false)
    {
        ArgumentNullException.ThrowIfNull(log);
        log.Write(LogKind.Head, "نسخة المحل الأسبوعية");
        await One.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Choice(stationRoot) is not { } c) { log.Write(LogKind.Bad, "لسّا ما اخترت قرص للنسخة"); return JobResult.Done(false); }
            string id = c.Id;
            JobResult Wrong(string why)
            {
                log.Write(LogKind.Bad, why);
                Change(stationRoot, id, w => w with { Problem = why, Tried = DateTime.UtcNow });
                return JobResult.Done(false);
            }

            string? folder = await Task.Run(() => Find(c), ct).ConfigureAwait(false);
            if (folder is null || Info(folder) is not { } info)
            {
                log.Write(LogKind.Bad, "القرص «" + c.Disk + "» مش موصول (أو انمسح منه مجلد النسخة): وصّله وجرّب من جديد، أو اختار قرص غيره");
                return JobResult.Done(false);
            }
            if (!await ShopKitStore.CleanAsync("النسخة", "وممكن ينتقل لقرص النسخة", log, ct).ConfigureAwait(false)) return Wrong("في فيروس على هالكمبيوتر، فما انعملت نسخة لحتى ينضف");

            try
            {
                string here = ShopKitStore.Here();
                if (!info.Here.Equals(here, StringComparison.OrdinalIgnoreCase))
                {
                    // the settings came along to a new Windows or another PC: what lies there is all that is left of the old one
                    info = Begin(Path.GetPathRoot(folder)!, out string fresh);
                    log.Write(LogKind.Note, "هالويندوز غير يلي انعملت عليه النسخة القديمة: ببلّش نسخة جديدة، والقديمة بتضل متل ما هي بـ " + folder);
                    folder = fresh;
                    Change(stationRoot, id, w => w with { Id = info.Id, Here = here, At = null });
                    id = info.Id;
                }
                log.Write(LogKind.Info, stationRoot + "  ←  " + folder);
                string to = folder;
                var end = behind ? await BackgroundWork.RunAsync("نسخة المحل الأسبوعية", () => Copy(stationRoot, to, info, log, ct), ct).ConfigureAwait(false)
                    : await Task.Run(() => Copy(stationRoot, to, info, log, ct), ct).ConfigureAwait(false);
                string problem = end.Failed.Count == 0 ? string.Empty : N(end.Failed.Count) + " ملف ما انتسخ، والباقي انتسخ وسليم";
                Change(stationRoot, id, w => w with
                {
                    At = DateTime.UtcNow, Files = end.Files, Bytes = end.Bytes, Problem = problem, Tried = DateTime.UtcNow, Told = null,
                    Disk = ShopKitStore.Targets().FirstOrDefault(t => to.StartsWith(t.Root, StringComparison.OrdinalIgnoreCase)) is { } now ? NameOf(now) : w.Disk,
                });
                return new JobResult(end.Failed.Count == 0, false, [new JobLink("folder", to, "افتح مجلد النسخة")]);
            }
            catch (KitWriter.StoppedException e) { return Wrong(e.Message); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Wrong("ما قدرت أكتب النسخة: " + e.Message); }
        }
        finally { One.Release(); }
    }

    internal sealed record BackupEnd(int Files, long Bytes, int Written, int Dropped, int Mended, IReadOnlyList<(string What, string Why)> Failed);

    internal static BackupEnd Copy(string stationRoot, string folder, BackupInfo info, IJobLog log, CancellationToken ct)
    {
        // one of the station's lists that a power cut damaged is put right from its own copy before it is taken along
        JobBookStore.Read(stationRoot);
        ShopToolStore.Read(stationRoot);
        VaultStore.Read(stationRoot);

        string data = Path.Combine(folder, ShopBackup.DataFolder), listPath = Path.Combine(folder, ShopBackup.ListName);
        string old = Path.Combine(folder, ShopBackup.OldFolder, ShopBackup.OldName(DateTime.Now));
        Directory.CreateDirectory(data);
        var (now, from, unseen) = Look(stationRoot, ct);
        if (now.Count == 0) throw new KitWriter.StoppedException("ما لقيت ولا ملف للمحل بـ " + stationRoot);
        foreach (var d in unseen) log.Write(LogKind.Warn, "  ما بينفتح: " + d);

        var there = KitCopy.Look(data, ct: ct).Files;
        foreach (var f in there.Where(f => f.Rel.EndsWith(ShopBackup.PartSuffix, StringComparison.OrdinalIgnoreCase))) File.Delete(f.Path);
        var lying = there.Where(f => !f.Rel.EndsWith(ShopBackup.PartSuffix, StringComparison.OrdinalIgnoreCase)).ToDictionary(f => f.Rel, f => f.Bytes, StringComparer.OrdinalIgnoreCase);
        // what is on the list and lies there: the list on the disk follows every step from here on
        var list = ReadList(folder).Where(f => lying.TryGetValue(f.Path, out long size) && size == f.Bytes)
            .GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
        var plan = ShopBackup.Compare(now, list.Values.ToList(), lying, unseen);
        long need = plan.Write.Sum(f => f.Bytes);
        log.Write(LogKind.Info, N(now.Count) + " ملف بالمحل  ·  جديد أو متغيّر: " + N(plan.Write.Count) + " (" + FormatPlan.Size(need) + ")" + (plan.Gone.Count > 0 ? "  ·  انمسح من المحل: " + N(plan.Gone.Count) : string.Empty));
        MakeRoom(folder, need, log);

        var failed = new List<(string What, string Why)>();
        var fresh = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int written = 0, mended = 0;
        void Save() => SafeFile.Put(listPath, ShopBackup.WriteList(list.Values));

        // what lies at a place makes room for the new one: kept in Old, unless it is the same or of no use there
        void Aside(string rel, string? sha)
        {
            string path = Path.Combine(data, rel);
            if (!File.Exists(path)) return;
            bool same = sha is not null && (list.TryGetValue(rel, out var was) ? was.Sha256 : KitCopy.Fingerprint(path, ct).Sha256) == sha;
            if (same || !ShopBackup.KeepsOld(rel)) { File.Delete(path); return; }
            string to = Path.Combine(old, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(path, to);
        }

        bool Put(string rel, bool rotten = false)
        {
            string path = Path.Combine(data, rel), part = path + ShopBackup.PartSuffix;
            for (int turn = 1; ; turn++)
            {
                try
                {
                    if (File.Exists(part)) File.Delete(part);
                    if (!File.Exists(from[rel])) return false;                          // it left meanwhile: the next copy sees that
                    long when = File.GetLastWriteTimeUtc(from[rel]).Ticks;               // before it is read: a change during the copy is seen the next time
                    var f = KitCopy.Copy(from[rel], part, rel, ct);
                    if (KitCopy.Fingerprint(part, ct).Sha256 != f.Sha256)
                    {
                        File.Delete(part);
                        if (turn == 1) continue;
                        failed.Add((rel, "القرص رجّعه غير ما انكتب، مرتين"));
                        return false;
                    }
                    if (rotten) File.Delete(path); else Aside(rel, f.Sha256);
                    File.Move(part, path);
                    list[rel] = new BackupFile(f.Sha256, f.Bytes, when, rel);
                    fresh.Add(rel);
                    return true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    KitWriter.StopIfLost(e, folder);
                    if (turn == 1) { Thread.Sleep(300); continue; }                      // a program had it for a moment
                    failed.Add((rel, e.Message));
                    return false;
                }
            }
        }

        try
        {
            var pace = new KitCopy.Pace(log, "انتسخ", need);
            var saved = Stopwatch.StartNew();
            foreach (var f in plan.Write)
            {
                ct.ThrowIfCancellationRequested();
                if (Put(f.Path)) { written++; pace.Add(f.Bytes); }
                if (saved.Elapsed.TotalSeconds > 60) { Save(); saved.Restart(); }
            }
            foreach (var rel in plan.Gone)
            {
                ct.ThrowIfCancellationRequested();
                try { Aside(rel, null); list.Remove(rel); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { KitWriter.StopIfLost(e, folder); failed.Add((rel, e.Message)); }
            }
            DropEmpty(data);

            // every file, also those of the weeks before: a disk forgets quietly
            var rest = list.Values.Where(f => !fresh.Contains(f.Path)).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
            var check = new KitCopy.Pace(log, "انفحص", rest.Sum(f => f.Bytes));
            foreach (var f in rest)
            {
                ct.ThrowIfCancellationRequested();
                if (!Sound(folder, f, ct))
                {
                    int before = failed.Count;
                    if (from.ContainsKey(f.Path) && Put(f.Path, rotten: true)) mended++;
                    else
                    {
                        list.Remove(f.Path);
                        if (failed.Count == before) failed.Add((f.Path, "خرب على قرص النسخة"));
                    }
                }
                check.Add(f.Bytes);
            }
        }
        finally
        {
            // cut off or not: what is there now is what the list says
            try { Save(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Warn("نسخة المحل: " + e.Message); }
        }

        var end = new BackupEnd(list.Count, list.Values.Sum(f => f.Bytes), written, plan.Gone.Count, mended, failed);
        Write(folder, info with { AppVersion = ShopKitStore.AppVersion(), Windows = ShopKitStore.WindowsName(), Finished = DateTime.UtcNow, Files = end.Files, Bytes = end.Bytes });
        DropOld(folder, ShopBackup.KeepOld, DateTime.Now - ShopBackup.OldLives);
        KitCopy.Flush(Path.GetPathRoot(folder)!);

        log.Write(LogKind.Ok, "انتسخ " + N(written) + " ملف" + (plan.Gone.Count > 0 ? "  ·  " + N(plan.Gone.Count) + " انمسح من المحل، ونسخته محفوظة بمجلد Old" : string.Empty));
        if (mended > 0) log.Write(LogKind.Warn, N(mended) + " ملف كان خربان على قرص النسخة وانكتب من جديد: هالقرص عم يتعب، الأحسن تجيب غيره");
        foreach (var (what, why) in failed.Take(25)) log.Write(LogKind.Warn, "  ما انتسخ: " + what + "  ·  " + why);
        log.Write(failed.Count == 0 ? LogKind.Ok : LogKind.Warn, "✔ بالنسخة " + N(end.Files) + " ملف (" + FormatPlan.Size(end.Bytes) + ")، كلهم انقروا من القرص وطلعوا سليمين" + (failed.Count > 0 ? "، ما عدا " + N(failed.Count) : string.Empty));
        return end;
    }

    /// <summary>The station's files as they are now, by their path in it, and the folders that could not be looked into.</summary>
    private static (List<StationFile> Now, Dictionary<string, string> From, List<string> Unseen) Look(string stationRoot, CancellationToken ct)
    {
        var now = new List<StationFile>();
        var from = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var unseen = new List<string>();
        string root = Path.GetFullPath(stationRoot);
        foreach (var part in ShopKitStore.Station(root, ct))
        {
            unseen.AddRange(part.Look.Denied.Select(d => Path.GetRelativePath(root, d)));
            foreach (var f in part.Look.Files)
            {
                string rel = Path.Combine(part.To, f.Rel);
                var file = new FileInfo(f.Path);
                if (!ShopBackup.Takes(rel) || !file.Exists || !from.TryAdd(rel, f.Path)) continue;
                now.Add(new StationFile(rel, file.Length, file.LastWriteTimeUtc.Ticks));
            }
        }
        return (now, from, unseen);
    }

    private static IReadOnlyList<BackupFile> ReadList(string folder)
    {
        try { return ShopBackup.ReadList(File.ReadAllText(Path.Combine(folder, ShopBackup.ListName))); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return []; }
    }

    private static bool Sound(string folder, BackupFile f, CancellationToken ct)
    {
        try
        {
            var (sha, size) = KitCopy.Fingerprint(Path.Combine(folder, ShopBackup.DataFolder, f.Path), ct);
            return size == f.Bytes && sha == f.Sha256;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { KitWriter.StopIfLost(e, folder); return false; }
    }

    /// <summary>Earlier versions give way when there is no room; the copy itself never does.</summary>
    private static void MakeRoom(string folder, long need, IJobLog log)
    {
        var drive = new DriveInfo(Path.GetPathRoot(folder)!);
        for (int keep = ShopBackup.KeepOld; !ShopKit.Fits(drive.AvailableFreeSpace, need); keep--)
        {
            if (keep == 0) throw new KitWriter.StoppedException("القرص ما بيساع: بدها " + FormatPlan.Size(need + ShopKit.Margin) + " والفاضي " + FormatPlan.Size(drive.AvailableFreeSpace));
            if (DropOld(folder, keep - 1, DateTime.MaxValue) > 0) log.Write(LogKind.Note, "المكان ضيّق: مسحت أقدم نسخ الملفات المتغيّرة من مجلد Old");
        }
    }

    private static int DropOld(string folder, int keep, DateTime before)
    {
        string old = Path.Combine(folder, ShopBackup.OldFolder);
        if (!Directory.Exists(old)) return 0;
        int n = 0;
        foreach (var name in ShopBackup.OldToDrop(Directory.EnumerateDirectories(old).Select(Path.GetFileName).OfType<string>(), keep, before))
        {
            try { Directory.Delete(Path.Combine(old, name), recursive: true); n++; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Info("نسخة المحل: " + e.Message); }
        }
        return n;
    }

    private static void DropEmpty(string dir)
    {
        foreach (var d in Directory.GetDirectories(dir))
        {
            DropEmpty(d);
            try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
