using System.Globalization;
using System.Text.Json;
using Alyman.Core;
using Alyman.Core.Devices;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>On the old PC: makes the kit, and only calls it one when every file on the drive was read back and is right.</summary>
public static partial class ShopKitStore
{
    private const string ExeName = "ALYMAN.exe";

    /// <summary>What a file takes on a drive beyond its bytes, on average, with the big clusters of exFAT.</summary>
    private const long PerFile = 32 * 1024;

    private static IReadOnlyList<KitFound> _kits = [];

    /// <summary>The kits the last look found: the page may only ask to check one of these.</summary>
    public static IReadOnlyList<KitFound> LastKits => Volatile.Read(ref _kits);

    /// <summary>One thing that goes into the kit.</summary>
    /// <param name="To">Its folder in the kit; empty for the kit's own.</param>
    internal sealed record Part(string Say, string To, FolderLook Look);

    /// <summary>Everything of the station that goes along: what the technician put there too, not only the folders ALYMAN made.</summary>
    internal static List<Part> Station(string stationRoot, CancellationToken ct)
    {
        var list = new List<Part>();
        string root = Path.GetFullPath(stationRoot);
        if (!Directory.Exists(root)) return list;
        var single = KitCopy.Look(root, deep: false, ct: ct);
        list.Add(new Part("ملفات البرنامج", string.Empty, single with { Files = single.Files.Where(f => KitRules.TakesFile(f.Rel)).ToList() }));
        foreach (var dir in new DirectoryInfo(root).EnumerateDirectories().Where(d => KitRules.TakesFolder(d.Name) && d.LinkTarget is null).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
            list.Add(new Part(dir.Name, dir.Name, KitCopy.Look(dir.FullName, ct: ct)));
        string copies = ShopFiles.Copies(root), needs = Path.Combine(root, "logs", "Driver-Needed.json");
        if (Directory.Exists(copies)) list.Add(new Part("نسخ الشغل اليومية", Path.GetRelativePath(root, copies), KitCopy.Look(copies, ct: ct)));
        if (File.Exists(needs)) list.Add(new Part("الأجهزة يلي ناطرة تعريف", "logs", new FolderLook([new FoundFile(needs, Path.GetFileName(needs), new FileInfo(needs).Length)], 0, [])));
        return list;
    }

    /// <summary>The kits that lie on the drives now, newest first.</summary>
    public static IReadOnlyList<KitFound> Kits()
    {
        string here = Here();
        var list = new List<KitFound>();
        foreach (var t in Targets())
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(t.Root, ShopKit.FolderPrefix + "*"))
                    // without kit.json it was cut off half way (the program was closed, the PC switched off): it is shown as what it is
                    list.Add(Read(dir) is { } k ? new KitFound(dir, k.Machine, k.Created, k.Files, k.Bytes, k.Complete, k.Source.Equals(here, StringComparison.OrdinalIgnoreCase))
                        : new KitFound(dir, string.Empty, Directory.GetCreationTime(dir), 0, 0, false, false));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        list.Sort((a, b) => b.Created.CompareTo(a.Created));
        Volatile.Write(ref _kits, list);
        return list;
    }

    public static async Task<JobResult> CreateAsync(string stationRoot, string driveRoot, IReadOnlyList<WipedItem> items, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(log);
        var target = ShopKit.IsDriveRoot(driveRoot) ? (await Task.Run(() => KitTargets(), ct).ConfigureAwait(false)).FirstOrDefault(t => t.Root.Equals(driveRoot, StringComparison.OrdinalIgnoreCase)) : null;
        if (target is null) { log.Write(LogKind.Bad, "القرص مش موجود أو مش جاهز: وصّل الفلاشة وحدّث القائمة"); return JobResult.Done(false); }
        log.Write(LogKind.Head, "حقيبة نقل المحل ← " + target.Root);

        if (!await CleanAsync("الحقيبة", "وممكن ينتقل مع الأدوات للكمبيوتر الجديد", log, ct).ConfigureAwait(false)) return JobResult.Done(false);

        // 1. drivers that came with the flash tools on this PC go into the vault first, so they travel with it
        log.Write(LogKind.Head, "١. تعاريف الجوالات يلي على هالكمبيوتر ← خزنة اليمان");
        int vault = await LearnAsync(stationRoot, log, ct).ConfigureAwait(false);

        // 2. what goes in, whether it fits, and whether the drive can hold every single file: all before the first byte
        log.Write(LogKind.Head, "٢. حساب الحجم");
        var parts = await Task.Run(() => Station(stationRoot, ct), ct).ConfigureAwait(false);
        var own = await Task.Run(() => items.Select(i => (Item: i, Part: new Part(NameOf(i), KitRules.FolderFor(i), FormatCheck.Again(i, stationRoot, ct)))).ToList(), ct).ConfigureAwait(false);
        var all = parts.Concat(own.Select(o => o.Part)).ToList();
        long bytes = all.Sum(p => p.Look.Bytes), files = all.Sum(p => p.Look.Files.Count);
        long need = bytes + files * PerFile + DriversNeed(stationRoot) + (Environment.ProcessPath is { } me && File.Exists(me) ? new FileInfo(me).Length : 0);
        long free = new DriveInfo(target.Root).AvailableFreeSpace;
        log.Write(LogKind.Info, N((int)files) + " ملف  ·  " + FormatPlan.Size(bytes) + "، وفوقها نسخة تعاريف الكمبيوتر");
        if (!ShopKit.Fits(free, need))
        {
            log.Write(LogKind.Bad, "المساحة ما بتكفي: بدها حوالي " + FormatPlan.Size(need + ShopKit.Margin) + " والفاضي " + FormatPlan.Size(free) + ". شيل علامة عن المجلدات الكبيرة أو استعمل هارد أكبر");
            return JobResult.Done(false);
        }
        var tooBig = target.Format.StartsWith("FAT", StringComparison.OrdinalIgnoreCase) ? all.SelectMany(p => p.Look.Files).Where(f => f.Bytes > KitRules.Fat32Limit).ToList() : [];
        if (tooBig.Count > 0)
        {
            log.Write(LogKind.Bad, "هالقرص نوعه FAT32 وما بيقبل ملف أكبر من 4 GB، وفي " + N(tooBig.Count) + ":");
            foreach (var f in tooBig.Take(10)) log.Write(LogKind.Info, "  " + f.Path + "  (" + FormatPlan.Size(f.Bytes) + ")");
            log.Write(LogKind.Note, "الحل: قرص تاني نوعه NTFS أو exFAT، أو فضّي هالفلاشة وافرمتها exFAT (الفورمات بيمسح يلي عليها)، أو شيل العلامة عن المجلد يلي فيه الملف");
            return JobResult.Done(false);
        }

        DateTime now = DateTime.Now;
        string kit = Path.Combine(target.Root, ShopKit.FolderName(Environment.MachineName, now));
        for (int n = 2; Directory.Exists(kit) && n < 10; n++) kit = Path.Combine(target.Root, ShopKit.FolderName(Environment.MachineName, now) + "_" + N(n));
        if (Directory.Exists(kit)) { log.Write(LogKind.Bad, "في حقائب كثير بنفس الدقيقة: جرّب بعد دقيقة"); return JobResult.Done(false); }
        Directory.CreateDirectory(kit);
        bool done = false;
        try
        {
            var result = await Task.Run(() => FillAsync(stationRoot, target, kit, now, vault, parts, own, bytes, log, ct), ct).ConfigureAwait(false);
            done = true;
            return result;
        }
        catch (KitWriter.StoppedException e)
        {
            log.Write(LogKind.Bad, e.Message);
            return JobResult.Done(false);
        }
        finally
        {
            // half a kit looks like a whole one: it does not stay
            if (!done && Directory.Exists(kit))
            {
                log.Write(LogKind.Note, "الحقيبة ما كملت، عم امسح الناقصة من " + target.Root + " حتى ما تنلخبط فيها");
                CatalogFetcher.TryDelete(kit);
            }
        }
    }

    private static string NameOf(WipedItem i) => i.Kind switch
    {
        "files" => @"ملفات بـ C:\", "homefiles" => "ملفات بمجلد " + i.User, "root" => @"C:\" + i.Name, _ => i.Name + (i.Mine ? string.Empty : " (" + i.User + ")"),
    };

    private static async Task<int> LearnAsync(string stationRoot, IJobLog log, CancellationToken ct)
    {
        int before = VaultStore.Read(stationRoot).Packages.Count;
        var index = await PcInfIndex.GetAsync(stationRoot, [], ct, rebuild: true).ConfigureAwait(false);
        var keys = AutoHeal.Keys(ModeDrivers.All.Select(m => m.HardwareId));
        var folders = PcInfIndex.Find(index, keys).Select(Path.GetDirectoryName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var folder in folders)
        {
            ct.ThrowIfCancellationRequested();
            try { await Task.Run(() => VaultStore.Learn(stationRoot, folder, log, ct), ct).ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write(LogKind.Info, "  ما قدرت آخذ " + folder + ": " + e.Message); }
        }
        int vault = VaultStore.Read(stationRoot).Packages.Count;
        log.Write(LogKind.Ok, "الخزنة: " + N(vault) + " حزمة" + (vault > before ? " (انضاف " + N(vault - before) + " من الكمبيوتر)" : string.Empty));
        return vault;
    }

    private static async Task<JobResult> FillAsync(string stationRoot, KitTarget target, string kit, DateTime now, int vault, List<Part> parts, List<(WipedItem Item, Part Part)> own, long bytes, IJobLog log, CancellationToken ct)
    {
        var w = new KitWriter(kit, ct);
        var pace = new KitCopy.Pace(log, "انتسخ", bytes);
        void Take(Part p)
        {
            int bad = w.Failed.Count;
            foreach (var f in p.Look.Files) if (w.Add(f.Path, Path.Combine(p.To, f.Rel))) pace.Add(f.Bytes);
            foreach (var d in p.Look.Denied) w.Fail(d, "ما انفتح المجلد");
            bad = w.Failed.Count - bad;
            log.Write(bad == 0 ? LogKind.Ok : LogKind.Warn, "  " + p.Say + ": " + N(p.Look.Files.Count) + " ملف  ·  " + FormatPlan.Size(p.Look.Bytes) + (bad > 0 ? "  ·  ما انقرأ " + N(bad) : string.Empty));
            if (p.Look.Cloud > 0) log.Write(LogKind.Info, "    و " + N(p.Look.Cloud) + " ملف موجود بـ OneDrive بس (مو على هالقرص): بيرجع لما تسجّل دخولك");
        }

        log.Write(LogKind.Head, "٣. البرنامج والخزنة والأدوات");
        if (Environment.ProcessPath is { } exe && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(exe)) { if (w.Add(exe, ExeName)) log.Write(LogKind.Ok, "  " + ExeName); }
        else w.Fail(ExeName, "ما لقيت ملف البرنامج");
        foreach (var p in parts.Where(p => p.Look.Files.Count + p.Look.Denied.Count > 0)) Take(p);

        log.Write(LogKind.Head, "٤. ملفاتك");
        if (own.Count == 0) log.Write(LogKind.Warn, "  ما اخترت ولا مجلد: يلي على سطح المكتب والتنزيلات والمستندات رح يروح مع الفورمات");
        foreach (var (_, p) in own) Take(p);

        log.Write(LogKind.Head, "٥. نسخة من كل تعاريف هالكمبيوتر");
        string backup = DriverBackup.NewName(Environment.MachineName, now);
        string to = Path.Combine(DriverBackupStore.Root(kit), backup);
        var (infs, code) = await DriverBackupStore.ExportAsync(to, log, ct).ConfigureAwait(false);
        if (infs == 0) backup = string.Empty;
        if (infs == 0 && OemInfs() > 0 || infs > 0 && code != 0) w.Fail("DriverBackup", "ويندوز ما صدّر كل التعاريف (رمز " + N(code) + ")");
        w.AddMade(to, DriverStoreFolder);
        await SetupDriversAsync(kit, w, log, ct).ConfigureAwait(false);

        log.Write(LogKind.Head, "٦. القوائم");
        var apps = Apps();
        var personal = own.Select(o => new KitFiles(o.Part.To, o.Item.Kind, o.Item.Name, o.Item.User, o.Item.Mine, o.Part.Look.Files.Count, o.Part.Look.Bytes)).ToList();
        var manifest = new KitManifest(2, Environment.MachineName, Here(), WindowsName(), now, AppVersion(), backup, vault, apps, Environment.OSVersion.Version.Build, personal,
            WithWindows: await AutoStart.IsOnAsync(ct).ConfigureAwait(false));
        await File.WriteAllTextAsync(Path.Combine(kit, ShopKit.AppsName), ShopKit.AppsText(manifest), Utf8Bom, ct).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(kit, ShopKit.ReadmeName), ShopKit.Readme(manifest), Utf8Bom, ct).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(kit, KitRules.MapName), FormatPlan.MapText(FormatCheck.Read()), Utf8Bom, ct).ConfigureAwait(false);
        foreach (var name in new[] { ShopKit.AppsName, ShopKit.ReadmeName, KitRules.MapName }) w.AddMade(Path.Combine(kit, name));
        log.Write(LogKind.Ok, N(apps.Count) + " برنامج منصّب، منها " + N(apps.Count(a => a.ShopTool)) + " أداة محل (أولها بالملف " + ShopKit.AppsName + ")، وخريطة الأقراص بالملف " + KitRules.MapName);

        // the drive itself is asked, file by file: a bad stick says "written" and gives something else back
        log.Write(LogKind.Head, "٧. فحص الحقيبة: قراءة كل ملف من القرص ومقارنته بالأصل");
        w.Check(new KitCopy.Pace(log, "انفحص", w.Bytes), log);

        manifest = manifest with { Files = w.Files.Count, Bytes = w.Bytes, Complete = w.Failed.Count == 0 };
        await File.WriteAllTextAsync(Path.Combine(kit, KitRules.ListName), KitRules.WriteList(w.Files), Utf8Bom, ct).ConfigureAwait(false);
        await File.WriteAllTextAsync(ManifestPath(kit), JsonSerializer.Serialize(manifest, Json), Utf8Bom, ct).ConfigureAwait(false);
        KitCopy.Flush(target.Root);

        var links = new List<JobLink> { new("folder", kit, "افتح مجلد الحقيبة") };
        if (!manifest.Complete || Read(kit) is not { } back || back.Files != w.Files.Count || ReadList(kit).Count != w.Files.Count)
        {
            log.Write(LogKind.Bad, "⛔ لا تفرمت لسّا: " + (w.Failed.Count > 0 ? N(w.Failed.Count) + " ملف ما دخل الحقيبة أو ما انقرأ منها صح:" : "الفلاشة ما رجّعت قوائم الحقيبة صح، جرّب غيرها"));
            foreach (var (what, why) in w.Failed.Take(25)) log.Write(LogKind.Warn, "  " + what + "  ·  " + why);
            if (w.Failed.Count > 25) log.Write(LogKind.Info, "  … و " + N(w.Failed.Count - 25) + " غيرهم (كلهم بالسجل)");
            foreach (var (what, why) in w.Failed) AppLog.Info("الحقيبة ناقصة: " + what + ": " + why);
            log.Write(LogKind.Note, "سكّر البرامج يلي فاتحة هالملفات واعمل الحقيبة من جديد. وإذا بعض الملفات ما بتلزمك، انسخ المهم منها بإيدك");
            return new JobResult(false, false, links);
        }
        log.Write(LogKind.Ok, "✔ الحقيبة كاملة وانفحصت: " + N(manifest.Files) + " ملف  ·  " + FormatPlan.Size(manifest.Bytes) + "  ·  " + kit);
        if (target.SameDisk)
            log.Write(LogKind.Warn, "بس هالقسم على نفس قرص ويندوز: غلطة وحدة وقت الفورمات بتمسحه. انسخ مجلد الحقيبة على هارد خارجي أو فلاشة كمان قبل ما تفرمت");
        else log.Write(LogKind.Ok, "صار فيك تفرمت (بعد ما ينحل كل سطر أحمر بفحص الجاهزية). شيل الحقيبة من «إزالة الأجهزة بأمان»، ولا تخلّيها موصولة وقت التنصيب");
        log.Write(LogKind.Note, "بعد الفورمات: وصّلها، شغّل ALYMAN.exe منها، واكبس «ركّب المحل»");
        return new JobResult(true, false, links);
    }

    /// <summary>How many makers' drivers Windows has, by its own names for them.</summary>
    private static int OemInfs()
    {
        try { return Directory.EnumerateFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF"), "oem*.inf").Count(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>Where Windows keeps the driver it exported to a folder of the same name: the original to compare with.</summary>
    private static string? DriverStoreFolder(string exported)
    {
        string dir = Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository", Path.GetFileName(exported));
        return Directory.Exists(dir) ? dir : null;
    }

    /// <summary>
    /// The drivers of this PC's network cards and disk controllers once more, in folders the setup of Windows can be
    /// pointed to: without the one it does not see the disk, without the other it stops at the page that wants internet.
    /// </summary>
    private static async Task SetupDriversAsync(string kit, KitWriter w, IJobLog log, CancellationToken ct)
    {
        foreach (var p in FormatCheck.NeedsAtSetup().DistinctBy(p => p.Inf, StringComparer.OrdinalIgnoreCase))
        {
            string kind = Path.Combine(kit, KitRules.SetupFolder, FormatCheck.IsStorage(p) ? "Storage" : "Network"), name = KitRules.SafeName(p.Name), dir = Path.Combine(kind, name);
            for (int n = 2; Directory.Exists(dir); n++) dir = Path.Combine(kind, name + " " + N(n));
            Directory.CreateDirectory(dir);
            var r = await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), ["/export-driver", p.Inf, dir], TimeSpan.FromMinutes(5), ProcessRunner.Oem, ct).ConfigureAwait(false);
            if (r.ExitCode != 0 || !Directory.EnumerateFiles(dir, "*.inf", SearchOption.AllDirectories).Any()) { w.Fail(KitRules.SetupFolder + ": " + p.Name, "ويندوز ما صدّر تعريفه (رمز " + N(r.ExitCode) + ")"); continue; }
            w.AddMade(dir);
            log.Write(LogKind.Ok, "  " + KitRules.SetupFolder + ": " + p.Name);
        }
    }

    /// <summary>The kit's own list of its files.</summary>
    private static IReadOnlyList<KitFile> ReadList(string kit)
    {
        try { return File.Exists(Path.Combine(kit, KitRules.ListName)) ? KitRules.ReadList(File.ReadAllText(Path.Combine(kit, KitRules.ListName))) : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Whether a kit's file was written again after the kit was made: ALYMAN started from the kit keeps its own files there.</summary>
    private static bool ChangedSince(string kit, string path)
    {
        // both dates come from the same drive: FAT keeps local time, and a new Windows starts in another time zone
        try { return File.GetLastWriteTimeUtc(path) > File.GetLastWriteTimeUtc(ManifestPath(kit)).AddSeconds(2); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Reads a kit back once more, any time later: the day of the format is when it has to be whole.</summary>
    public static async Task<JobResult> VerifyAsync(string folder, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        log.Write(LogKind.Head, "فحص الحقيبة: " + folder);
        if (Read(folder) is not { } kit) { log.Write(LogKind.Bad, "ما في حقيبة هون: وصّل الهارد وحدّث القائمة"); return JobResult.Done(false); }
        if (kit.Version < 2) { log.Write(LogKind.Warn, "هالحقيبة من إصدار قديم وما فيها بصمات للملفات، فما بقدر أضمنها. اعمل وحدة جديدة"); return JobResult.Done(false); }
        var list = ReadList(folder);
        if (list.Count != kit.Files) { log.Write(LogKind.Bad, "⛔ قائمة الملفات نفسها ناقصة (" + N(list.Count) + " من " + N(kit.Files) + "): لا تعتمد على هالحقيبة، اعمل وحدة جديدة"); return JobResult.Done(false); }

        var bad = new List<string>();
        int changed = 0;
        await Task.Run(() =>
        {
            var pace = new KitCopy.Pace(log, "انفحص", kit.Bytes);
            foreach (var f in list)
            {
                ct.ThrowIfCancellationRequested();
                string path = Path.Combine(folder, f.Path);
                try
                {
                    if (!File.Exists(path)) { bad.Add(f.Path + "  ·  ناقص"); continue; }
                    var (sha, size) = KitCopy.Fingerprint(path, ct);
                    if (size == f.Bytes && sha.Equals(f.Sha256, StringComparison.OrdinalIgnoreCase)) { }
                    else if (ChangedSince(folder, path)) changed++;
                    else bad.Add(f.Path + "  ·  خربان");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { bad.Add(f.Path + "  ·  " + e.Message); }
                pace.Add(f.Bytes);
            }
        }, ct).ConfigureAwait(false);

        if (changed > 0) log.Write(LogKind.Info, N(changed) + " ملف تغيّر بعد ما انعملت (البرنامج اشتغل من الحقيبة): عادي");
        if (bad.Count > 0)
        {
            log.Write(LogKind.Bad, "⛔ " + N(bad.Count) + " ملف ناقص أو خربان: لا تعتمد على هالحقيبة، اعمل وحدة جديدة على قرص تاني");
            foreach (var b in bad.Take(25)) log.Write(LogKind.Warn, "  " + b);
            return JobResult.Done(false);
        }
        log.Write(LogKind.Ok, "✔ الحقيبة سليمة: " + N(list.Count) + " ملف  ·  " + FormatPlan.Size(kit.Bytes));
        if (!kit.Complete) log.Write(LogKind.Warn, "بس من وقت ما انعملت كان في ملفات ما دخلتها. الأحسن تعمل وحدة جديدة");
        else if (DateTime.Now - kit.Created > TimeSpan.FromDays(2)) log.Write(LogKind.Note, "عمرها " + N((int)(DateTime.Now - kit.Created).TotalDays) + " يوم: يلي انضاف من بعدها مو فيها. قبل الفورمات اعمل وحدة جديدة");
        return new JobResult(kit.Complete, false, [new JobLink("folder", folder, "افتح مجلد الحقيبة")]);
    }
}
