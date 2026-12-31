using System.Diagnostics;
using System.Globalization;
using Alyman.Core;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>On the new Windows: one job, started from the kit itself, that puts the shop back in its place.</summary>
public static partial class ShopKitStore
{
    /// <summary>Where ALYMAN lives on a PC.</summary>
    internal static string HomeStation => Path.Combine(FormatCheck.SystemRoot, "ALYMAN");

    private static bool SamePath(string a, string b) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    public static async Task<JobResult> RestoreAsync(string stationRoot, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (Read(stationRoot) is not { } kit) { log.Write(LogKind.Bad, "هالنسخة مش من حقيبة نقل (ما في " + ShopKit.ManifestName + ")"); return JobResult.Done(false); }
        log.Write(LogKind.Head, "تركيب المحل على هالكمبيوتر · الحقيبة من " + kit.Machine + " (" + kit.Created.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ")");
        bool restart = false, whole = true, moved = false;
        int step = 0;
        void Head(string title) => log.Write(LogKind.Head, "١٢٣٤٥٦٧"[step++] + ". " + title);

        // 1. the station moves from the kit to its place on this PC; a kit that was copied there by hand is there already
        string home = stationRoot;
        if (!SamePath(stationRoot, HomeStation))
        {
            Head("البرنامج والخزنة ← " + HomeStation);
            if (!await Task.Run(() => MoveIn(stationRoot, HomeStation, Environment.ProcessPath, log, ct), ct).ConfigureAwait(false)) return JobResult.Done(false);
            home = HomeStation;
            moved = true;
            if (kit.WithWindows && File.Exists(AppExe(home)))
            {
                string? why = await AutoStart.SetAsync(true, AppExe(home), ct).ConfigureAwait(false);
                log.Write(why is null ? LogKind.Ok : LogKind.Note, why is null ? "بيقلع مع ويندوز، متل ما كان على القديم" : "ما قدرت خلّيه يقلع مع ويندوز: " + why + ". شغّلها من أيقونة الساعة");
            }
        }

        Head("ملفاتك");
        whole &= await Task.Run(() => FilesBack(stationRoot, kit, log, ct), ct).ConfigureAwait(false);

        Head("تعاريف الكمبيوتر القديم");
        string drivers = Path.Combine(DriverBackupStore.Root(home), kit.DriverBackup);
        if (!DriverBackup.IsValidName(kit.DriverBackup) || !Directory.Exists(drivers)) log.Write(LogKind.Info, "ما في نسخة تعاريف بالحقيبة");
        else if (ShopKit.SameWindows(ShopKit.BuildOf(kit), Environment.OSVersion.Version.Build))
        {
            log.Write(LogKind.Note, "كل تعريف بينضاف للنظام، وبيشتغل بس على الجهاز يلي إله. ممكن ياخد كم دقيقة");
            restart |= (await DriverBackupStore.RestoreAsync(home, kit.DriverBackup, log, ct).ConfigureAwait(false)).RestartNeeded;
        }
        else
        {
            log.Write(LogKind.Note, "الحقيبة من " + kit.Windows + " وهالكمبيوتر " + WindowsName() + ": باخد من القديم بس يلي بيلزم، لأن ويندوز الجديد إله تعاريف أحدث");
            restart |= await KitDrivers.PutBackAsync(drivers, log, ct).ConfigureAwait(false);
        }

        Head("خزنة اليمان");
        whole &= (await VaultStore.VerifyAsync(home, log, ct).ConfigureAwait(false)).Ok;

        Head("تعاريف كل أوضاع الجوال");
        restart |= (await ModeDriverStore.PrepareAsync(home, null, log, ct).ConfigureAwait(false)).RestartNeeded;

        Head("برامج المحل");
        // a kit from before the station kept its own list of programs only has this one
        if (!kit.Source.Equals(Here(), StringComparison.OrdinalIgnoreCase))
        {
            try { await Task.Run(() => ProgramStore.Had(home, kit.Apps), ct).ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write(LogKind.Info, "ما قدرت احفظ قائمة البرامج القديمة: " + e.Message); }
        }
        var programs = await Task.Run(() => ProgramStore.Look(home), ct).ConfigureAwait(false);
        List<string> back = programs.Rows.Where(r => r.Had).Select(r => r.Program.Name).ToList(), hand = programs.Others.Where(o => o.ShopTool).Select(o => o.Name).ToList();
        if (back.Count + hand.Count == 0) log.Write(LogKind.Ok, "كل برامج المحل منصّبة");
        if (back.Count > 0)
        {
            log.Write(LogKind.Warn, "كانوا عندك وبيرجعوا بكبسة وحدة (" + N(back.Count) + "): " + string.Join("، ", back));
            log.Write(LogKind.Note, "صفحة «الفورمات والتجهيز» ← «برامج المحل» ← «نصّب المحدد»: كل برنامج بينزل من موقع شركته");
        }
        if (hand.Count > 0) log.Write(LogKind.Warn, "وبدها إيدك، لأن إلها حساب أو بوكس (" + N(hand.Count) + "): " + string.Join("، ", hand.Take(40)));
        if (back.Count + hand.Count > 0) log.Write(LogKind.Note, "القائمة كاملة بملف " + ShopKit.AppsName + " بمجلد البرنامج");

        // what this new Windows would do to the old flashing drivers, said now and not at the first phone
        var exe = AppExe(home);
        var rows = await Task.Run(() => FlashReadiness.Evaluate(WindowsReadiness.Read(), File.Exists(exe) ? CatalogSignature.TrustedFile(exe) : null), ct).ConfigureAwait(false);
        if (rows.Where(r => r.Level == Readiness.Warn).ToList() is { Count: > 0 } warns)
        {
            Head("انتبه بهالويندوز");
            foreach (var r in warns) log.Write(LogKind.Note, r.Title + ": " + r.Detail + (r.Fix.Length > 0 ? ". " + r.Fix : string.Empty));
        }

        foreach (var place in new[] { home, stationRoot }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try { await File.AppendAllTextAsync(RestoredPath(place), Here() + Environment.NewLine, ct).ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write(LogKind.Info, "ما قدرت سجّل إنو المحل تركّب بـ " + place + ": " + e.Message); }
        }

        log.Write(whole ? LogKind.Ok : LogKind.Warn, whole ? "✔ المحل تركّب على " + Environment.MachineName : "المحل تركّب على " + Environment.MachineName + "، بس في شغلات ما رجعت (مكتوبة فوق): الحقيبة لسّا فيها كل شي، لا تمسحها");
        if (restart) log.Write(LogKind.Note, "أعد تشغيل الكمبيوتر لإكمال التعاريف");
        if (moved) log.Write(LogKind.Note, "من هلّق شغّل البرنامج من " + home + ". اكبس الزر تحت، وبعدها فيك تشلح الحقيبة. خلّيها شهر على الأقل");
        var links = new List<JobLink>();
        if (moved && File.Exists(exe)) links.Add(new JobLink("app", exe, "افتح ALYMAN من مكانه الجديد"));
        links.Add(new JobLink("folder", home, "افتح مجلد البرنامج"));
        return new JobResult(whole, restart, links);
    }

    private static string AppExe(string station) => Path.Combine(station, ExeName);

    internal enum Placed { New, Same, Replaced, Beside, Failed }

    // ---------- the station ----------

    /// <summary>
    /// Copies the kit's station to its place, every file read back. What is there already and differs is not lost: it goes
    /// to Backups\BeforeKit-…. False when it cannot be: then nothing after it makes sense.
    /// </summary>
    internal static bool MoveIn(string kitRoot, string home, string? exe, IJobLog log, CancellationToken ct)
    {
        var look = KitCopy.Look(kitRoot, [.. new[] { KitRules.FilesFolder, KitRules.SetupFolder, "logs", "Temp", "NetStick" }.Select(f => Path.Combine(kitRoot, f))], ct: ct);
        var files = look.Files.Where(f => f.Rel.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal) || KitRules.TakesFile(f.Rel)
            || f.Rel is ShopKit.AppsName or ShopKit.ReadmeName or KitRules.MapName).ToList();
        string needs = Path.Combine("logs", "Driver-Needed.json");
        if (File.Exists(Path.Combine(kitRoot, needs))) files.Add(new FoundFile(Path.Combine(kitRoot, needs), needs, new FileInfo(Path.Combine(kitRoot, needs)).Length));
        long bytes = files.Sum(f => f.Bytes), free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(home))!).AvailableFreeSpace;
        if (!ShopKit.Fits(free, bytes)) { log.Write(LogKind.Bad, "المساحة على C: ما بتكفي: بدها " + FormatPlan.Size(bytes) + " والفاضي " + FormatPlan.Size(free)); return false; }

        var known = ReadList(kitRoot).ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        string aside = Path.Combine(home, "Backups", "BeforeKit-" + DateTime.Now.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture));
        int moved = 0, replaced = 0, damaged = 0;
        var failed = new List<string>();
        var pace = new KitCopy.Pace(log, "انتسخ", bytes);
        void Put(string from, string rel)
        {
            ct.ThrowIfCancellationRequested();
            var (how, file, why) = Place(from, Path.Combine(home, rel), Path.Combine(aside, rel), ct);
            if (how == Placed.Failed) { failed.Add(rel + "  ·  " + why); return; }
            moved++;
            if (how == Placed.Replaced) replaced++;
            if (file is not null && known.TryGetValue(rel, out var was) && was.Sha256 != file.Sha256 && !ChangedSince(kitRoot, from)) { damaged++; log.Write(LogKind.Warn, "  " + rel + ": خرب على الفلاشة من وقت ما انعملت الحقيبة"); }
            pace.Add(file?.Bytes ?? 0);
        }

        foreach (var f in files) Put(f.Path, f.Rel);
        // the program: this very copy, unless a newer one is there already (it updates itself)
        if (exe is not null && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(exe))
        {
            if (VersionOf(AppExe(home)) is { } there && VersionOf(exe) is { } mine && there > mine) log.Write(LogKind.Info, "  في نسخة أحدث من البرنامج بمكانها (" + there + "): خلّيتها");
            else Put(exe, ExeName);
        }
        else failed.Add(ExeName);
        // last of all: before it the place is not a kit that was set up
        foreach (var name in new[] { KitRules.ListName, ShopKit.ManifestName }) if (File.Exists(Path.Combine(kitRoot, name))) Put(Path.Combine(kitRoot, name), name);

        log.Write(failed.Count + damaged == 0 ? LogKind.Ok : LogKind.Warn, "انتسخ " + N(moved) + " ملف" + (replaced > 0 ? "  ·  " + N(replaced) + " كان إلهم نسخة مختلفة هون: القديمة صارت بـ " + aside : string.Empty)
            + (damaged > 0 ? "  ·  " + N(damaged) + " خربان من الفلاشة" : string.Empty));
        foreach (var f in failed.Take(25)) log.Write(LogKind.Warn, "  ما انتسخ: " + f);
        if (File.Exists(AppExe(home)) && Read(home) is not null) return true;
        log.Write(LogKind.Bad, "ما قدرت أركّب البرنامج على " + home + ": انسخ مجلد الحقيبة لهناك بإيدك وشغّل ALYMAN.exe منه");
        return false;
    }

    private static Version? VersionOf(string exe)
    {
        try { return File.Exists(exe) && Version.TryParse(FileVersionInfo.GetVersionInfo(exe).FileVersion, out var v) ? v : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Copies one file next to its place, reads it back, and only then puts it there. A different file that is there goes
    /// to <paramref name="aside"/>; when that is null it stays, and the kit's one is put beside it under another name.
    /// </summary>
    internal static (Placed How, KitFile? File, string Why) Place(string from, string to, string? aside, CancellationToken ct)
    {
        string part = to + ".kit-part";
        try
        {
            if (File.Exists(part)) File.Delete(part);
            var f = KitCopy.Copy(from, part, to, ct);
            if (KitCopy.Fingerprint(part, ct).Sha256 != f.Sha256) { File.Delete(part); return (Placed.Failed, null, "ما انكتب صح على C:"); }
            var how = Placed.New;
            if (File.Exists(to))
            {
                if (new FileInfo(to).Length == f.Bytes && KitCopy.Fingerprint(to, ct).Sha256 == f.Sha256) { File.Delete(part); return (Placed.Same, f, string.Empty); }
                if (aside is not null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(aside)!);
                    File.Move(to, aside);
                    how = Placed.Replaced;
                }
                else
                {
                    string name = Path.Combine(Path.GetDirectoryName(to)!, Path.GetFileNameWithoutExtension(to) + " (من الحقيبة");
                    for (int n = 1; ; n++)
                    {
                        string beside = name + (n > 1 ? " " + N(n) : string.Empty) + ")" + Path.GetExtension(to);
                        if (!File.Exists(beside)) { File.Move(part, beside); return (Placed.Beside, f, string.Empty); }
                        if (new FileInfo(beside).Length == f.Bytes && KitCopy.Fingerprint(beside, ct).Sha256 == f.Sha256) { File.Delete(part); return (Placed.Same, f, string.Empty); }
                    }
                }
            }
            File.Move(part, to);
            return (how, f, string.Empty);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            try { File.Delete(part); } catch (Exception x) when (x is IOException or UnauthorizedAccessException or DirectoryNotFoundException) { }
            return (Placed.Failed, null, e.Message);
        }
    }

    // ---------- the technician's own files ----------

    /// <summary>Where a folder of the kit goes on this PC. Null: nowhere, it stays in the kit.</summary>
    internal static string? PlaceOf(KitFiles f)
    {
        string me = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), documents = FormatCheck.KnownPath("documents");
        bool known = KitRules.KnownKinds.Contains(f.Kind);
        if (!known && f.Kind is not ("home" or "root" or "files" or "homefiles")) return null;
        if (f.Kind is "home" or "root" && !KitRules.IsPlainName(f.Name)) return null;
        if (f.Kind == "files") return FormatCheck.SystemRoot;
        if (f.Kind == "root") return KitRules.IsOfWindows(f.Name) ? null : Path.Combine(FormatCheck.SystemRoot, f.Name);
        // OneDrive fills its own folder again by itself: an old copy in it would come back twice
        if (f is { Mine: true, Kind: "home" }) return f.Name.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase) ? Path.Combine(documents, "ملفات " + f.Name) : Path.Combine(me, f.Name);
        if (f.Mine) return known ? FormatCheck.KnownPath(f.Kind) : me;
        if (!KitRules.IsPlainName(f.User)) return null;
        string name = known ? KitRules.KnownFolder(f.Kind) : f.Name;
        if (Environment.GetEnvironmentVariable("PUBLIC") is { Length: > 0 } shared && Path.GetFileName(shared).Equals(f.User, StringComparison.OrdinalIgnoreCase)) return Path.Combine(shared, name);
        return Path.Combine(documents, "ملفات " + f.User, name);      // another user of the old PC, who does not exist here yet
    }

    /// <summary>The folders go back where they were. Nothing that is there is overwritten.</summary>
    internal static bool FilesBack(string kitRoot, KitManifest kit, IJobLog log, CancellationToken ct)
    {
        var all = (kit.Personal ?? []).Select(f => (Item: f, From: Path.Combine(kitRoot, f.Folder), To: PlaceOf(f))).Where(x => Directory.Exists(x.From)).ToList();
        // the station that was moved to C: has the kit's list but not these folders: they lie in the kit alone
        bool whole = !(kit.Personal ?? []).Any(f => f.Files > 0 && !Directory.Exists(Path.Combine(kitRoot, f.Folder)));
        if (!whole) log.Write(LogKind.Warn, "ملفاتك مو بهالمجلد، هي بالحقيبة على الهارد: إذا لسّا ما رجعت، وصّله وشغّل ALYMAN.exe منه واكبس «ركّب المحل»");
        if (all.Count == 0) { if (whole) log.Write(LogKind.Info, "ما في ملفات شخصية بالحقيبة"); return whole; }
        long bytes = all.Sum(x => x.Item.Bytes), free = new DriveInfo(FormatCheck.SystemRoot).AvailableFreeSpace;
        if (!ShopKit.Fits(free, bytes))
        {
            log.Write(LogKind.Warn, "ملفاتك " + FormatPlan.Size(bytes) + " والفاضي على C: " + FormatPlan.Size(free) + ": ما رجّعتها. هي بالحقيبة بمجلد " + KitRules.FilesFolder + "، انسخها وين ما بدك");
            return false;
        }
        var pace = new KitCopy.Pace(log, "رجع", bytes);
        foreach (var (item, from, to) in all)
        {
            if (to is null) { log.Write(LogKind.Warn, "  " + item.Folder + ": ما عرفت مكانه، ضلّ بالحقيبة"); whole = false; continue; }
            int put = 0, beside = 0, same = 0;
            var failed = new List<string>();
            foreach (var f in KitCopy.Look(from, ct: ct).Files)
            {
                ct.ThrowIfCancellationRequested();
                var (how, _, why) = Place(f.Path, Path.Combine(to, f.Rel), null, ct);
                if (how == Placed.Failed) failed.Add(f.Rel + "  ·  " + why);
                else if (how == Placed.Beside) beside++;
                else if (how == Placed.Same) same++;
                else put++;
                pace.Add(f.Bytes);
            }
            log.Write(failed.Count == 0 ? LogKind.Ok : LogKind.Warn, "  " + to + ": رجع " + N(put + beside) + (same > 0 ? "  ·  موجود أصلاً " + N(same) : string.Empty)
                + (beside > 0 ? "  ·  " + N(beside) + " انحط جنب ملف بنفس الاسم «من الحقيبة»" : string.Empty) + (failed.Count > 0 ? "  ·  ما رجع " + N(failed.Count) : string.Empty));
            foreach (var x in failed.Take(10)) log.Write(LogKind.Warn, "    " + x);
            whole &= failed.Count == 0;
        }
        return whole;
    }
}
