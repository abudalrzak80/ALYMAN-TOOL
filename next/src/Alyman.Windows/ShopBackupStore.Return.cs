using System.Globalization;
using Alyman.Core;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;
using Alyman.Core.Reports;

namespace Alyman.Windows;

/// <summary>Reading a copy through, and putting the shop back from it.</summary>
public static partial class ShopBackupStore
{
    /// <summary>Reads every file of a copy from its disk and holds it against the list. Changes nothing.</summary>
    public static async Task<JobResult> CheckAsync(string folder, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        log.Write(LogKind.Head, "فحص النسخة " + folder);
        await One.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                var list = ReadList(folder);
                if (list.Count == 0) { log.Write(LogKind.Bad, "النسخة فاضية أو قائمتها مش موجودة"); return JobResult.Done(false); }
                var pace = new KitCopy.Pace(log, "انفحص", list.Sum(f => f.Bytes));
                var bad = new List<string>();
                foreach (var f in list)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!Sound(folder, f, ct)) bad.Add(f.Path);
                    pace.Add(f.Bytes);
                }
                if (bad.Count == 0) { log.Write(LogKind.Ok, "✔ " + N(list.Count) + " ملف (" + FormatPlan.Size(list.Sum(f => f.Bytes)) + ")، كلهم سليمين"); return JobResult.Done(true); }
                log.Write(LogKind.Bad, N(bad.Count) + " ملف خربان أو ناقص من " + N(list.Count) + ":");
                foreach (var b in bad.Take(25)) log.Write(LogKind.Warn, "  " + b);
                log.Write(LogKind.Note, "اكبس «انسخ هلّق»: يلي لسّا موجود بالمحل بينكتب من جديد. وإذا تكرّرت، القرص تعبان وبدو تبديل");
                return JobResult.Done(false);
            }, ct).ConfigureAwait(false);
        }
        catch (KitWriter.StoppedException e) { log.Write(LogKind.Bad, e.Message); return JobResult.Done(false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write(LogKind.Bad, "ما انقرت النسخة: " + e.Message); return JobResult.Done(false); }
        finally { One.Release(); }
    }

    /// <summary>
    /// Puts the shop back from a copy. Nothing at the station is lost: its lists get what they miss, and a file that
    /// differs is kept in Backups\BeforeReturn-….
    /// </summary>
    public static async Task<JobResult> ReturnAsync(string stationRoot, string folder, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        log.Write(LogKind.Head, "رجوع بيانات المحل من " + folder);
        await One.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Info(folder) is not { } info) { log.Write(LogKind.Bad, "هالنسخة ما انقرت: وصّل القرص وحدّث القائمة"); return JobResult.Done(false); }
            log.Write(LogKind.Info, "من الكمبيوتر " + info.Machine + (info.Finished is { } at ? "  ·  " + at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "  ·  ما كانت خلصت"));
            if (!await ShopKitStore.CleanAsync("الرجوع", "وممكن يوصل لملفات المحل", log, ct).ConfigureAwait(false)) return JobResult.Done(false);
            bool ok = await Task.Run(() => Return(stationRoot, folder, info, log, ct), ct).ConfigureAwait(false);
            ok &= (await VaultStore.VerifyAsync(stationRoot, log, ct).ConfigureAwait(false)).Ok;
            if (Choice(stationRoot) is null && ShopKitStore.Targets().FirstOrDefault(t => folder.StartsWith(t.Root, StringComparison.OrdinalIgnoreCase)) is { } disk)
            {
                AppSettings.Change(stationRoot, s => s with { Weekly = new BackupChoice(info.Id, NameOf(disk), ShopKitStore.Here(), DateTime.UtcNow) });
                log.Write(LogKind.Note, "ومن هلّق النسخة الأسبوعية بتضل على نفس القرص: " + NameOf(disk));
            }
            log.Write(ok ? LogKind.Ok : LogKind.Warn, ok ? "✔ بيانات المحل رجعت" : "رجع يلي بيرجع، وفي شغلات ما رجعت (مكتوبة فوق): خلّي القرص عندك");
            return new JobResult(ok, false, [new JobLink("folder", stationRoot, "افتح مجلد البرنامج")]);
        }
        catch (KitWriter.StoppedException e) { log.Write(LogKind.Bad, e.Message); return JobResult.Done(false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write(LogKind.Bad, "ما قدرت أكمّل: " + e.Message); return JobResult.Done(false); }
        finally { One.Release(); }
    }

    /// <param name="room">For the tests: how much is free on the station's disk.</param>
    internal static bool Return(string stationRoot, string folder, BackupInfo info, IJobLog log, CancellationToken ct, long? room = null)
    {
        var list = ReadList(folder);
        if (list.Count == 0) { log.Write(LogKind.Bad, "النسخة فاضية أو قائمتها مش موجودة"); return false; }
        bool same = info.Here.Equals(ShopKitStore.Here(), StringComparison.OrdinalIgnoreCase);
        string data = Path.Combine(folder, ShopBackup.DataFolder);
        string aside = Path.Combine(stationRoot, "Backups", "BeforeReturn-" + ShopBackup.OldName(DateTime.Now));
        // a vault package that is whole here stays with its own files and its own line in the list
        var sound = VaultStore.Read(stationRoot).Packages.Where(p => VaultStore.Check(stationRoot, p, ct).Count == 0).ToList();
        var stay = sound.Select(p => @"Drivers\Vault\" + p.Folder + "\\").ToList();
        var failed = new List<(string What, string Why)>();
        int back = 0, already = 0, replaced = 0;
        List<BackupFile> joins = [], missing = [];
        log.Write(LogKind.Progress, "عم شوف شو ناقص هون…");
        var compared = new KitCopy.Pace(log, "انقارن", list.Sum(f => f.Bytes));
        foreach (var f in list)
        {
            ct.ThrowIfCancellationRequested();
            string to = Path.Combine(stationRoot, f.Path);
            var way = ShopBackup.WayBack(f.Path, same);
            if (way == ShopBackup.Way.Leave) continue;
            if (way == ShopBackup.Way.Join) { joins.Add(f); continue; }                 // last: the vault's list only once its files are there
            if (way == ShopBackup.Way.IfMissing && File.Exists(to) || stay.Any(s => f.Path.StartsWith(s, StringComparison.OrdinalIgnoreCase)) || IsHere(to, f, ct)) already++;
            else missing.Add(f);
            compared.Add(f.Bytes);
        }
        // room only for what is written: most of a shop that lost one folder is still there
        long bytes = missing.Sum(f => f.Bytes), need = bytes + joins.Sum(f => f.Bytes), free = room ?? new DriveInfo(Path.GetPathRoot(Path.GetFullPath(stationRoot))!).AvailableFreeSpace;
        if (!ShopKit.Fits(free, need)) { log.Write(LogKind.Bad, "المساحة ما بتكفي: بدها " + FormatPlan.Size(need + ShopKit.Margin) + " والفاضي " + FormatPlan.Size(free)); return false; }

        var pace = new KitCopy.Pace(log, "رجع", bytes);
        foreach (var f in missing)
        {
            ct.ThrowIfCancellationRequested();
            string to = Path.Combine(stationRoot, f.Path);
            if (!Sound(folder, f, ct)) { failed.Add((f.Path, "خربان بالنسخة، فما لمست يلي هون")); continue; }
            var (how, _, why) = ShopKitStore.Place(Path.Combine(data, f.Path), to, Path.Combine(aside, f.Path), ct);
            switch (how)
            {
                case ShopKitStore.Placed.Failed: failed.Add((f.Path, why)); break;
                case ShopKitStore.Placed.Same: already++; break;
                default: back++; if (how == ShopKitStore.Placed.Replaced) replaced++; break;
            }
            pace.Add(f.Bytes);
        }

        foreach (var f in joins)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!Sound(folder, f, ct)) { failed.Add((f.Path, "خربان بالنسخة، فما لمست يلي هون")); continue; }
                string text = File.ReadAllText(Path.Combine(data, f.Path));
                if (f.Path.Equals(ShopBackup.VisitsPath, StringComparison.OrdinalIgnoreCase))
                {
                    int had = JobBookStore.Read(stationRoot).Visits.Count, has = JobBookStore.ChangeByHand(stationRoot, h => JobBook.Join(h, JobBook.Parse(text))).Visits.Count;
                    log.Write(LogKind.Ok, "سجل الزبائن: رجع " + N(Math.Max(0, has - had)) + " زيارة، وصاروا " + N(has));
                }
                else if (f.Path.Equals(ShopBackup.ToolsPath, StringComparison.OrdinalIgnoreCase)) ShopToolStore.Change(stationRoot, h => ShopTools.Join(h, ShopTools.Parse(text)));
                else if (f.Path.Equals(ShopBackup.GuardPath, StringComparison.OrdinalIgnoreCase)) GuardStore.Join(stationRoot, DriverGuard.Parse(text));
                else VaultStore.Join(stationRoot, text, sound.Select(p => p.Name).ToList());
                back++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { KitWriter.StopIfLost(e, folder); failed.Add((f.Path, e.Message)); }
        }

        log.Write(failed.Count == 0 ? LogKind.Ok : LogKind.Warn, "رجع " + N(back) + " ملف  ·  " + N(already) + " موجودين هون"
            + (replaced > 0 ? "  ·  " + N(replaced) + " كان إلهم نسخة مختلفة هون: محفوظة بـ " + aside : string.Empty));
        foreach (var (what, why) in failed.Take(25)) log.Write(LogKind.Warn, "  ما رجع: " + what + "  ·  " + why);
        return failed.Count == 0;
    }

    /// <summary>The very same file is at its place here. One that cannot be read is not: putting it back says why.</summary>
    private static bool IsHere(string path, BackupFile f, CancellationToken ct)
    {
        try { return new FileInfo(path) is { Exists: true } i && i.Length == f.Bytes && KitCopy.Fingerprint(path, ct).Sha256 == f.Sha256; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
