using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Alyman.Core;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>A drive the network stick can be on, and what is on it already.</summary>
public sealed record NetTarget(string Root, string Label, string Kind, long FreeBytes, DateTime? Made, int Packages, int Needs);

/// <summary>
/// Writes the network stick (see <see cref="NetStick"/>) on the shop's PC, and brings an older one up to date: only what
/// is missing or was changed is written again. Every package is the exact file of the list, from Microsoft's own
/// servers, and every driver in it carries Microsoft's signature; the program on the stick is always the shop's own copy.
/// </summary>
public static class NetStickStore
{
    private static readonly UTF8Encoding Utf8Bom = new(encoderShouldEmitUTF8Identifier: true);
    private const long MaxPackage = 300L << 20;

    /// <summary>A package takes about this many times its download once it is unpacked.</summary>
    private const int Unpacked = 3;

    private static string N(long n) => n.ToString(CultureInfo.InvariantCulture);
    private static string Mb(long b) => N((b + (1 << 20) - 1) >> 20) + " MB";

    public static string Folder(string driveRoot) => Path.Combine(driveRoot, NetStick.FolderName);

    private static string? TextOf(string path)
    {
        // a stick has been in other PCs: never read more than such a list can be
        try { return File.Exists(path) && new FileInfo(path).Length < 4 << 20 ? File.ReadAllText(path) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static StickManifest? ReadManifest(string stick) => NetStick.Read(TextOf(Path.Combine(stick, NetStick.ManifestName)));
    public static IReadOnlyList<StickNeed> ReadNeeds(string stick) => NetStick.ReadNeeds(TextOf(Path.Combine(stick, NetStick.NeededName)));

    /// <summary>The drives it can go to (never the Windows drive), USB sticks first.</summary>
    public static IReadOnlyList<NetTarget> Targets() => ShopKitStore.Targets().Select(t =>
    {
        var m = ReadManifest(Folder(t.Root));
        return new NetTarget(t.Root, t.Label, t.Kind, t.FreeBytes, m?.Made, m?.Packages.Count ?? 0, ReadNeeds(Folder(t.Root)).Count);
    }).OrderBy(t => t.Kind == "usb" ? 0 : 1).ThenBy(t => t.Root, StringComparer.Ordinal).ToList();

    /// <summary>What a new stick takes.</summary>
    public static long Need() => NetPackages.All.Sum(p => p.Bytes) * Unpacked + (Environment.ProcessPath is { } exe && File.Exists(exe) ? new FileInfo(exe).Length : 0);

    public static async Task<JobResult> CreateAsync(string stationRoot, string driveRoot, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        var target = ShopKit.IsDriveRoot(driveRoot) ? ShopKitStore.Targets().FirstOrDefault(t => t.Root.Equals(driveRoot, StringComparison.OrdinalIgnoreCase)) : null;
        if (target is null) { log.Write(LogKind.Bad, "القرص مش موجود أو مش جاهز: وصّل الفلاشة وحدّث القائمة"); return JobResult.Done(false); }
        log.Write(LogKind.Head, "فلاشة تعاريف الشبكة ← " + target.Root);
        if (!await ShopKitStore.CleanAsync("الفلاشة", "وممكن ينتقل معها لكمبيوترات الزباين", log, ct).ConfigureAwait(false)) return JobResult.Done(false);

        string stick = Folder(target.Root);
        long need = ReadManifest(stick) is null ? Need() : 200L << 20;      // an older stick only gets what is new
        if (target.FreeBytes < need + NetStick.Margin)
        {
            log.Write(LogKind.Bad, "المساحة ما بتكفي: بدها حوالي " + Mb(need + NetStick.Margin) + " والفاضي " + Mb(target.FreeBytes));
            return JobResult.Done(false);
        }
        try { return await MakeAsync(stationRoot, stick, NetPackages.All, Environment.ProcessPath, log, ct).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Write(LogKind.Bad, "ما قدرت اكتب على الفلاشة: " + e.Message);
            log.Write(LogKind.Note, "تأكد إنها ما انشلحت وما عليها حماية كتابة، وجرّب مرة تانية: بيكمّل من محل ما وقف");
            return JobResult.Done(false);
        }
    }

    /// <summary>
    /// A virus of a customer's PC hides the folders of a stick and makes files read-only, which then cannot be written
    /// over: everything of ours is an ordinary file again.
    /// </summary>
    private static void Unlock(string stick)
    {
        const FileAttributes Odd = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly;
        var all = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var folder = new DirectoryInfo(stick);
        foreach (var f in folder.EnumerateFileSystemInfos("*", all).Prepend(folder).Where(f => (f.Attributes & Odd) != 0).ToList())
            f.Attributes &= ~Odd;
    }

    /// <summary>One package while the stick is made.</summary>
    /// <param name="Files">Where it comes from when it is not one of the list's: a card's own driver, found in the library.</param>
    private sealed record Item(string UpdateId, string Name, string Version, NetPackage? Listed, IReadOnlyList<CatalogFile> Files)
    {
        public string Folder => NetStick.FolderFor(Name, Version, UpdateId);
    }

    /// <param name="exe">The program to put on the stick; null leaves it out (a test).</param>
    internal static async Task<JobResult> MakeAsync(string stationRoot, string stick, IReadOnlyList<NetPackage> wanted, string? exe, IJobLog log, CancellationToken ct)
    {
        string drivers = Path.Combine(stick, NetStick.DriversName);
        Directory.CreateDirectory(drivers);
        await Task.Run(() => Unlock(stick), ct).ConfigureAwait(false);
        var old = ReadManifest(stick);
        var done = new List<StickPackage>();
        string exeHash = old?.ExeSha256 ?? string.Empty;
        void Save() => WriteText(Path.Combine(stick, NetStick.ManifestName), NetStick.Write(new StickManifest(1, DateTime.Now, AppVersion(), exeHash, done)));

        // 1. what is there already, and whether another PC changed it
        var again = new List<Item>();      // cards' own packages that were changed: fetched again
        if (old is not null)
        {
            log.Write(LogKind.Progress, "فحص يلي عالفلاشة…");
            string there = Path.Combine(stick, NetStick.ExeName);
            if (old.ExeSha256.Length > 0 && File.Exists(there) && !(await Task.Run(() => HashOf(there), ct).ConfigureAwait(false)).Equals(old.ExeSha256, StringComparison.OrdinalIgnoreCase))
            {
                log.Write(LogKind.Bad, "⚠ ملف البرنامج يلي عالفلاشة انبدّل من بعد ما انكتب: غالباً فيروس من كمبيوتر زبون. رح ينكتب من جديد من نسخة المحل");
                log.Write(LogKind.Note, "افحص الفلاشة كلها: كبسة يمين عليها ← Scan with Microsoft Defender. ولا تفتح منها شي قبل الفحص");
            }
            // a file put beside the program is loaded with it: switched off by its name, not deleted
            foreach (var f in Directory.EnumerateFiles(stick).Where(f => NetStick.IsStranger(Path.GetFileName(f))).ToList())
            {
                log.Write(LogKind.Bad, "⚠ ملف غريب جنب البرنامج عالفلاشة: " + Path.GetFileName(f) + ". انعطل (صار اسمه " + Path.GetFileName(f) + ".blocked). افحص الفلاشة بـ Microsoft Defender");
                File.SetAttributes(f, FileAttributes.Normal);
                File.Move(f, f + ".blocked", overwrite: true);
            }
            int changed = 0;
            foreach (var p in old.Packages)
            {
                ct.ThrowIfCancellationRequested();
                bool stays = p.Extra || wanted.Any(w => w.UpdateId.Equals(p.UpdateId, StringComparison.OrdinalIgnoreCase));
                if (stays && await Task.Run(() => Intact(Path.Combine(drivers, p.Folder), p), ct).ConfigureAwait(false)) { done.Add(p); continue; }
                if (stays) changed++;
                if (p.Extra && !wanted.Any(w => w.UpdateId.Equals(p.UpdateId, StringComparison.OrdinalIgnoreCase))) again.Add(new Item(p.UpdateId, p.Name, p.Version, null, []));
                CatalogFetcher.TryDelete(Path.Combine(drivers, p.Folder));      // a name from our own list, checked by NetStick.Read
            }
            if (changed > 0) log.Write(LogKind.Warn, "  " + N(changed) + " حزمة ناقصة أو متغيّرة: بتنكتب من جديد");
            if (done.Count > 0) log.Write(LogKind.Ok, "  " + N(done.Count) + " حزمة سليمة متل ما هي");
        }

        // 2. the packages of the list that are missing
        var todo = wanted.Where(w => !done.Any(d => d.UpdateId.Equals(w.UpdateId, StringComparison.OrdinalIgnoreCase)))
            .Select(w => new Item(w.UpdateId, w.Name, w.Version, w, [])).Concat(again).ToList();
        int failed = 0;
        string work = Path.Combine(stationRoot, "Temp", "NetStick-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(work);
            if (todo.Count > 0)
            {
                log.Write(LogKind.Head, "تعاريف كروت الشبكة: " + N(todo.Count) + " حزمة (" + Mb(todo.Sum(t => t.Listed?.Bytes ?? 0)) + ") من مكتبة مايكروسوفت");
                failed += await FillAsync(stationRoot, drivers, work, todo, false, null, done, Save, log, ct).ConfigureAwait(false);
            }

            // the station keeps the packages of today's list only
            foreach (var cab in Directory.Exists(Path.Combine(stationRoot, "NetStick")) ? Directory.GetFiles(Path.Combine(stationRoot, "NetStick"), "*.cab") : [])
                if (!wanted.Any(w => w.UpdateId.Equals(Path.GetFileNameWithoutExtension(cab), StringComparison.OrdinalIgnoreCase))) CatalogFetcher.TryDelete(cab);

            // 3. cards met at customers' that the stick had nothing for
            var needs = ReadNeeds(stick);
            if (needs.Count > 0)
            {
                var left = await AnswerAsync(stationRoot, stick, drivers, work, needs, done, Save, log, ct).ConfigureAwait(false);
                if (left.Count == 0) CatalogFetcher.TryDelete(Path.Combine(stick, NetStick.NeededName));
                else WriteText(Path.Combine(stick, NetStick.NeededName), NetStick.WriteNeeds(left));
            }
        }
        finally { CatalogFetcher.TryDelete(work); }

        // 4. the program itself: this very copy, never the one that was on the stick
        if (exe is not null && File.Exists(exe))
        {
            log.Write(LogKind.Progress, "نسخ البرنامج…");
            string to = Path.Combine(stick, NetStick.ExeName);
            exeHash = await Task.Run(() => HashOf(exe), ct).ConfigureAwait(false);
            if (!File.Exists(to) || !(await Task.Run(() => HashOf(to), ct).ConfigureAwait(false)).Equals(exeHash, StringComparison.OrdinalIgnoreCase))
            {
                await Task.Run(() => File.Copy(exe, to + ".new", overwrite: true), ct).ConfigureAwait(false);
                File.Move(to + ".new", to, overwrite: true);
            }
        }
        Save();
        var made = ReadManifest(stick)!;
        WriteText(Path.Combine(stick, NetStick.ReadmeName), NetStick.Readme(made));

        bool ok = failed == 0 && done.Count > 0;
        log.Write(ok ? LogKind.Ok : LogKind.Warn, "الفلاشة جاهزة: " + N(done.Count) + " حزمة تعاريف  ·  " + Mb(done.Sum(p => p.Files.Sum(f => f.Size)))
            + (failed > 0 ? "  ·  ما نزل " + N(failed) + ": جدّدها مرة تانية بعد شوي" : string.Empty));
        log.Write(LogKind.Note, "على كمبيوتر الزبون: افتح مجلد " + NetStick.FolderName + " وشغّل " + NetStick.ExeName + ". وقبل ما تشلح الفلاشة: «إخراج آمن»");
        return new JobResult(ok, false, [new JobLink("folder", stick, "افتح مجلد الفلاشة")]);
    }

    /// <summary>Downloads side by side, then unpacks, checks and writes one after another. Returns how many could not be had.</summary>
    private static async Task<int> FillAsync(string stationRoot, string drivers, string work, IReadOnlyList<Item> items, bool extra, Func<string, bool>? fits,
        List<StickPackage> done, Action save, IJobLog log, CancellationToken ct)
    {
        string cache = Path.Combine(stationRoot, "NetStick");
        Directory.CreateDirectory(cache);
        int got = 0, noNet = 0;
        var cabs = new string?[items.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, items.Count), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (i, token) =>
        {
            cabs[i] = Kept(cache, items[i]);
            if (cabs[i] is null)
            {
                if (Volatile.Read(ref noNet) >= 3) return;      // the line is down: once is enough to say it
                try { cabs[i] = await CabAsync(cache, work, items[i], log, token).ConfigureAwait(false); }
                catch (HttpRequestException e)
                {
                    if (Interlocked.Increment(ref noNet) == 3) log.Write(LogKind.Bad, "  الإنترنت مقطوع: " + e.Message + ". جدّد الفلاشة لما يرجع، بيكمّل من محل ما وقف");
                    return;
                }
            }
            int n = Interlocked.Increment(ref got);
            if (n % 5 == 0 && n < items.Count) log.Write(LogKind.Progress, "  نزل " + N(n) + " من " + N(items.Count) + "…");
        }).ConfigureAwait(false);

        int failed = 0;
        for (int i = 0; i < items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = items[i];
            if (cabs[i] is not { } cab) { failed++; continue; }
            string dir = Path.Combine(work, N(i));
            try
            {
                await CatalogFetcher.UnpackAsync(cab, dir, ct, keep: true).ConfigureAwait(false);
                bool good = await Task.Run(() => OnlySigned(dir) && (fits is null || fits(dir)), ct).ConfigureAwait(false);
                if (!good) { log.Write(LogKind.Warn, "  " + item.Name + " " + item.Version + ": ما فيها تعريف شبكة موقّع من مايكروسوفت: انتركت"); failed++; continue; }
                var files = await Task.Run(() => CopyIn(dir, Path.Combine(drivers, item.Folder), ct), ct).ConfigureAwait(false);
                done.Add(new StickPackage(item.UpdateId, item.Name, item.Version, item.Folder, extra || item.Listed is null, files));
                save();
                log.Write(LogKind.Ok, "  ✔ " + item.Name + "  ·  " + item.Version);
            }
            finally { CatalogFetcher.TryDelete(dir); }
        }
        return failed;
    }

    private static string KeptAt(string cache, string updateId) => Path.Combine(cache, updateId.ToLowerInvariant() + ".cab");

    /// <summary>The station's own copy of a package, when it is the very file of the list.</summary>
    private static string? Kept(string cache, Item item)
    {
        if (item.Listed is not { } p || KeptAt(cache, p.UpdateId) is not { } kept || !File.Exists(kept)) return null;
        try { return HashOf(kept).Equals(p.Sha256, StringComparison.OrdinalIgnoreCase) ? kept : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The package's file from Microsoft's servers; null (and why) when it cannot be had. Throws when they cannot be reached at all.</summary>
    private static async Task<string?> CabAsync(string cache, string work, Item item, IJobLog log, CancellationToken ct)
    {
        string kept = KeptAt(cache, item.UpdateId);
        string part = Path.Combine(work, item.UpdateId + ".part");
        try
        {
            if (item.Listed is { } p)
            {
                var from = new List<Uri> { p.Url };
                for (int i = 0; i < from.Count; i++)
                {
                    try
                    {
                        if (VendorSuiteStore.Pinned(await VendorSuiteStore.DownloadAsync(from[i], part, p.Bytes, DriverCatalog.IsTrustedDownload, ct).ConfigureAwait(false), p.Sha256))
                        { File.Move(part, kept, overwrite: true); return kept; }
                        log.Write(LogKind.Warn, "  " + p.Name + " " + p.Version + ": الملف مش نفس الملف المفحوص: انرفض");
                    }
                    catch (HttpRequestException e) when (e.StatusCode is not null) { }
                    // it moved: the library itself says where it is now
                    if (i == 0) from.AddRange((await CatalogFetcher.FilesAsync(p.UpdateId, ct).ConfigureAwait(false)).Select(f => f.Url).Where(u => u != p.Url));
                }
                log.Write(LogKind.Warn, "  " + p.Name + " " + p.Version + ": ما عادت موجودة بمكتبة مايكروسوفت");
                return null;
            }
            var files = item.Files.Count > 0 ? item.Files : await CatalogFetcher.FilesAsync(item.UpdateId, ct).ConfigureAwait(false);
            foreach (var f in files)
                if (await CatalogFetcher.DownloadAsync(f, part, MaxPackage, log, ct).ConfigureAwait(false)) return part;
            log.Write(LogKind.Warn, "  " + item.Name + ": ما قدرت نزّل تعريفه");
            return null;
        }
        catch (Exception e) when (e is HttpRequestException { StatusCode: not null } or IOException or UnauthorizedAccessException or OperationCanceledException && !ct.IsCancellationRequested)
        { log.Write(LogKind.Warn, "  " + item.Name + " " + item.Version + ": فشل التنزيل: " + e.Message); return null; }
    }

    /// <summary>Looks the cards of the list up in the library, each for its own PC's Windows. Returns those still without a driver.</summary>
    private static async Task<IReadOnlyList<StickNeed>> AnswerAsync(string stationRoot, string stick, string drivers, string work, IReadOnlyList<StickNeed> needs,
        List<StickPackage> done, Action save, IJobLog log, CancellationToken ct)
    {
        log.Write(LogKind.Head, "كروت طلعت عند زباين وما كان إلها تعريف: " + N(needs.Count));
        var left = new List<StickNeed>();
        foreach (var need in needs)
        {
            ct.ThrowIfCancellationRequested();
            var part = NetStick.PartFor(need);
            string name = NetStick.MakerOf(need.Ids) is { Length: > 0 } m ? m : need.Name;
            if (!need.Tried && await Task.Run(() => NetStickDoctor.ReadDrivers(stick, need.Build).Any(d => NetStick.Rank(d.Ids, part) is not null), ct).ConfigureAwait(false))
            { log.Write(LogKind.Ok, "  ✔ " + name + "  ·  " + need.Ids[0] + ": صار تعريفه عالفلاشة"); continue; }
            log.Write(LogKind.Progress, "  البحث عن " + need.Ids[0] + "…");
            try
            {
                if (await PcCatalog.FindForAsync(part, need.Build, ct).ConfigureAwait(false) is not var (row, page))
                { log.Write(LogKind.Warn, "  " + name + "  ·  " + need.Ids[0] + ": مكتبة مايكروسوفت ما عندها تعريف إله"); left.Add(need); continue; }
                if (done.Any(d => d.UpdateId.Equals(row.Id, StringComparison.OrdinalIgnoreCase)))
                { log.Write(LogKind.Warn, "  " + name + "  ·  " + need.Ids[0] + ": مكتبة مايكروسوفت ما عندها غير يلي عالفلاشة وما مشي. جرّب تعريف الشركة من موقعها"); continue; }
                var files = await CatalogFetcher.FilesAsync(row.Id, ct).ConfigureAwait(false);
                var item = new Item(row.Id, page.Provider.Length > 0 ? page.Provider + " " + (NetStick.CardIds(need.Ids) is { Count: > 0 } c ? c[0].Split('&')[1] : string.Empty) : name, page.Version, null, files);
                bool Names(string dir) => Directory.EnumerateFiles(dir, "*.inf", SearchOption.AllDirectories).Any(i => NetStick.Rank(WindowsFit.IdsFor(File.ReadAllText(i), need.Build), part) is not null);
                if (await FillAsync(stationRoot, drivers, work, [item], true, Names, done, save, log, ct).ConfigureAwait(false) > 0) left.Add(need);
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
            { log.Write(LogKind.Warn, "  " + name + ": المكتبة ما ردّت، بيضل عالقائمة للمرة الجاية"); left.Add(need); }
        }
        return left;
    }

    /// <summary>Leaves only the INF files Microsoft signed; true when a network driver is among them.</summary>
    private static bool OnlySigned(string dir)
    {
        bool net = false;
        foreach (var folder in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories).Prepend(dir).ToList())
        {
            var good = VendorSuiteStore.Verified(folder);
            foreach (var inf in Directory.EnumerateFiles(folder, "*.inf").ToList())
                if (!good.Contains(inf, StringComparer.OrdinalIgnoreCase)) File.Delete(inf);
                else net |= PcParts.InfClass(File.ReadAllText(inf)) == NetStickDoctor.NetClass;
        }
        return net;
    }

    /// <summary>Copies a package's files to the stick and notes each one's fingerprint. The folder gets its name when all of it is there.</summary>
    private static List<StickFile> CopyIn(string from, string to, CancellationToken ct)
    {
        string half = to + ".part";
        CatalogFetcher.TryDelete(half);
        CatalogFetcher.TryDelete(to);
        var files = new List<StickFile>();
        var infs = Directory.EnumerateFiles(from, "*.inf", SearchOption.AllDirectories).Select(File.ReadAllText).ToList();
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).Where(f => NetStick.Belongs(Path.GetFileName(f), infs)))
        {
            ct.ThrowIfCancellationRequested();
            string rel = Path.GetRelativePath(from, f);
            string dest = Path.Combine(half, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(f, dest, overwrite: true);
            File.SetAttributes(dest, FileAttributes.Normal);
            files.Add(new StickFile(rel.Replace('\\', '/'), new FileInfo(f).Length, HashOf(f)));
        }
        Directory.Move(half, to);
        return files;
    }

    /// <summary>Every file of the package is there and is the one that was written.</summary>
    internal static bool Intact(string dir, StickPackage p)
    {
        try
        {
            return p.Files.Count > 0 && p.Files.All(f =>
            {
                string path = Path.Combine(dir, f.Path.Replace('/', Path.DirectorySeparatorChar));
                return File.Exists(path) && new FileInfo(path).Length == f.Size && HashOf(path).Equals(f.Sha256, StringComparison.OrdinalIgnoreCase);
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static string HashOf(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s));
    }

    internal static void WriteText(string path, string text)
    {
        File.WriteAllText(path + ".new", text, Utf8Bom);
        File.Move(path + ".new", path, overwrite: true);
    }

    private static string AppVersion() => Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? string.Empty;
}
