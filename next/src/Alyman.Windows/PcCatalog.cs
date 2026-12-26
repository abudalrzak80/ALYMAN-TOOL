using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Alyman.Core;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>
/// The drivers of any PC from Microsoft's drivers library, where the makers (Intel, AMD, NVIDIA, Realtek…) publish them
/// signed: each part is looked up by its own IDs (<see cref="PcParts"/> has the rules), and what is chosen is downloaded,
/// checked, installed, read back, and taken out again by itself when the part worked before and does not after.
/// </summary>
public static partial class PcCatalog
{
    /// <summary>The biggest package taken (a graphics driver is over 1 GB).</summary>
    public const long MaxBytes = 3L << 30;

    /// <summary>Parts looked up side by side; more would only make the library answer slower.</summary>
    private const int AtOnce = 5;

    private static string N(long n) => n.ToString(CultureInfo.InvariantCulture);
    private static string Sys(string exe) => Path.Combine(Environment.SystemDirectory, exe);

    [GeneratedRegex(@"\boem\d+\.inf\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Published();

    /// <summary>Every device that is there now, with its driver. A few milliseconds: read straight from Plug and Play.</summary>
    public static IReadOnlyList<PcPart> ReadParts() => DeviceProps.PresentIds().Select(DeviceProps.Part).OfType<PcPart>().ToList();

    // ---------- looking ----------

    /// <summary>Questions to the library at one time, from all the parts together: it is Microsoft's, and shared by everybody.</summary>
    private static readonly SemaphoreSlim Gate = new(8);

    private static async Task<T> Ask<T>(Func<Task<T>> question, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await question().ConfigureAwait(false); }
        finally { Gate.Release(); }
    }

    private static PcPartFinder Finder(int? build = null) => new(build ?? CatalogFetcher.Build, MaxBytes,
        (q, page, ct) => Ask(() => CatalogFetcher.SearchPageAsync(q, page, ct), ct), (id, ct) => Ask(() => CatalogFetcher.DetailAsync(id, ct), ct));

    /// <summary>The library's driver for a part of another PC, with that PC's Windows.</summary>
    internal static Task<(CatalogRow Row, CatalogDetail Detail)?> FindForAsync(PcPart part, int build, CancellationToken ct) => Finder(build).FindAsync(part, ct);

    /// <summary>Gives one part that has no working driver the library's one for it.</summary>
    /// <param name="check">Reads the part again after an install: its problem code, null when it is gone.</param>
    /// <returns>How it went, and whether it works only after a restart.</returns>
    public static async Task<(WebOutcome Outcome, bool Restart)> FixAsync(string stationRoot, PcPart part, Func<Task<int?>> check, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(log);
        (CatalogRow Row, CatalogDetail Detail)? hit;
        try { hit = await Finder().FindAsync(part, ct).ConfigureAwait(false); }
        catch (HttpRequestException e) when (e.StatusCode is null) { log.Write(LogKind.Info, "  ما قدرت أوصل لمكتبة مايكروسوفت: " + e.Message); return (WebOutcome.Offline, false); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        { log.Write(LogKind.Info, "  مكتبة مايكروسوفت ما ردّت: " + e.Message); return (WebOutcome.Failed, false); }
        if (hit is not var (row, page)) { log.Write(LogKind.Info, "  المكتبة ما عندها تعريف لهالقطعة بالذات"); return (WebOutcome.NotFound, false); }
        var (ok, _, restart) = await InstallAsync(stationRoot, Group([(part, row, page)]), log, ct).ConfigureAwait(false);
        if (ok > 0 && restart) return (WebOutcome.Fixed, true);       // Windows finishes it at the next start
        return (await check().ConfigureAwait(false) switch { null => WebOutcome.Gone, 0 => WebOutcome.Fixed, _ => WebOutcome.Failed }, restart);
    }

    /// <returns>The drivers worth offering and how many parts got no answer; null when the library could not be reached.</returns>
    public static async Task<(IReadOnlyList<PcDriverUpdate> Found, int Unanswered)?> ScanAsync(IReadOnlyList<PcPart> all, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(all);
        ArgumentNullException.ThrowIfNull(log);
        var parts = all.Where(p => PcParts.Need(p) != PartNeed.None).ToList();
        log.Write(LogKind.Info, "بدها بحث: " + N(parts.Count) + " (بلا تعريف أو معطوبة " + N(parts.Count(p => PcParts.Need(p) == PartNeed.Missing))
            + " · على تعريف ويندوز العام " + N(parts.Count(p => PcParts.Need(p) == PartNeed.Generic)) + " · تعريف شركة " + N(parts.Count(p => PcParts.Need(p) == PartNeed.Newer)) + ")");
        var finder = Finder();
        var found = new ConcurrentBag<(PcPart Part, CatalogRow Row, CatalogDetail Page)>();
        int done = 0, failed = 0;
        bool offline = false;
        int told = 0;
        void Tell() { if (Interlocked.Exchange(ref told, 1) == 0) log.Write(LogKind.Info, "  مكتبة مايكروسوفت طلبت نستنّى شوي. منكمّل لحالنا، ممكن ياخد كم دقيقة…"); }
        CatalogFetcher.Pace.Refused += Tell;
        try
        {
            await Parallel.ForEachAsync(parts, new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = ct }, async (part, token) =>
            {
                if (Volatile.Read(ref offline)) return;
                try
                {
                    if (await finder.FindAsync(part, token).ConfigureAwait(false) is var (row, page)) found.Add((part, row, page));
                }
                catch (HttpRequestException e) when (e.StatusCode is null) { Volatile.Write(ref offline, true); AppLog.Warn("مكتبة مايكروسوفت: " + e.Message); }
                catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !token.IsCancellationRequested)
                { Interlocked.Increment(ref failed); AppLog.Warn("مكتبة مايكروسوفت، " + part.Name + ": " + e.Message); }
                int n = Interlocked.Increment(ref done);
                if (n % 5 == 0 && n < parts.Count) log.Write(LogKind.Progress, "  انفحص " + N(n) + " من " + N(parts.Count) + "…");
            }).ConfigureAwait(false);
        }
        finally { CatalogFetcher.Pace.Refused -= Tell; }
        if (offline) return null;
        if (failed > 0) log.Write(LogKind.Warn, "  " + N(failed) + " جهاز ما ردّت المكتبة عنه: افحص مرة تانية بعد شوي");
        return (Group(found), failed);
    }

    /// <summary>One line for each driver, with every part it is for.</summary>
    internal static IReadOnlyList<PcDriverUpdate> Group(IEnumerable<(PcPart Part, CatalogRow Row, CatalogDetail Page)> found) => found
        // parts of one driver's long ID list are published as updates of their own: same name, same size, one driver
        .GroupBy(f => (f.Row.Title, f.Row.Bytes, f.Page.Version, f.Part.Class.ToUpperInvariant()))
        .Select(g =>
        {
            var list = g.OrderByDescending(f => f.Part.Code != 0).ThenBy(f => f.Part.InstanceId, StringComparer.OrdinalIgnoreCase).ToList();
            var (part, row, page) = list[0];
            string name = part.Name.Length > 0 ? part.Name : page.Title;
            return new PcDriverUpdate(string.Empty, row.Id, row.Title, part.Class.Length > 0 ? part.Class : PcDrivers.ClassOf(page.Class), page.Provider, PcParts.MatchOf(part, page) ?? string.Empty, page.Date, page.Version, row.Bytes,
                list.Count > 1 ? name + "  (+" + N(list.Count - 1) + ")" : name,
                part.Version, part.Date, part.Inf, DriverSource.Catalog, part.Code, PcParts.Need(part) == PartNeed.Generic,
                list.Select(f => f.Part.InstanceId).ToList());
        }).ToList();

    // ---------- installing ----------

    /// <param name="Extras">What only adds to the driver, and is given to Windows once it took that.</param>
    /// <param name="Trial">Another driver may be tried after this one: when it does not help it is taken out again, because Windows would go on preferring it.</param>
    internal sealed record Package(PcDriverUpdate Update, IReadOnlyList<PcPart> Before, IReadOnlyList<string> Infs, IReadOnlyList<string>? Extras = null, bool Trial = false);

    /// <summary>
    /// Everything is downloaded and checked first, then installed, the network's driver last: its installation cuts the
    /// internet for a moment. Returns how many were installed, how many not, and whether Windows wants a restart.
    /// </summary>
    /// <param name="told">Told how each one that was given to Windows went; one that could not be fetched is not among them.</param>
    public static async Task<(int Ok, int Bad, bool Restart)> InstallAsync(string stationRoot, IReadOnlyList<PcDriverUpdate> chosen, IJobLog log, CancellationToken ct, Action<PcDriverUpdate, bool>? told = null)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        ArgumentNullException.ThrowIfNull(log);
        string root = Path.Combine(stationRoot, "Temp", "PcDrivers-" + Guid.NewGuid().ToString("N")[..8]);
        int ok = 0, bad = 0;
        bool restart = false;
        try
        {
            Directory.CreateDirectory(root);
            var ready = new List<Package>();
            foreach (var u in chosen)
            {
                ct.ThrowIfCancellationRequested();
                log.Write(LogKind.Info, "↓ " + u.Device + "  ·  " + u.NewVersion + "  ·  " + N(Math.Max(1, u.Bytes >> 20)) + " MB");
                // the parts as they are now: something may have changed since the list was made
                var parts = (u.Parts ?? []).Select(DeviceProps.Part).OfType<PcPart>().ToList();
                if (parts.Count == 0) { log.Write(LogKind.Warn, "  الجهاز ما عاد موصول"); bad++; continue; }
                if (await FetchAsync(u, parts, Path.Combine(root, N(ready.Count + bad)), log, ct).ConfigureAwait(false) is { } p) ready.Add(p);
                else bad++;
            }
            foreach (var p in ready.OrderBy(p => p.Update.Class.Equals("Net", StringComparison.OrdinalIgnoreCase) ? 1 : 0))
            {
                ct.ThrowIfCancellationRequested();
                var (good, again) = await PutAsync(p, log).ConfigureAwait(false);      // never stopped half way
                restart |= again;
                told?.Invoke(p.Update, good);
                if (good) ok++; else bad++;
            }
        }
        finally { CatalogFetcher.TryDelete(root); }
        return (ok, bad, restart);
    }

    /// <summary>Room for the package, its files, and Windows' own copy of them.</summary>
    private static bool Fits(string dir, long bytes)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))!).AvailableFreeSpace > bytes * 5 + (1L << 30); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return true; }
    }

    /// <summary>Downloads, checks and unpacks one driver; null when anything about it is not right.</summary>
    internal static async Task<Package?> FetchAsync(PcDriverUpdate u, IReadOnlyList<PcPart> parts, string dir, IJobLog log, CancellationToken ct)
    {
        if (!Fits(dir, u.Bytes)) { log.Write(LogKind.Bad, "  ما في مساحة كافية على القرص لهالتعريف"); return null; }
        var infs = new List<string>();
        try
        {
            Directory.CreateDirectory(dir);
            var files = await CatalogFetcher.FilesAsync(u.UpdateId, ct).ConfigureAwait(false);
            if (files.Count == 0) { log.Write(LogKind.Warn, "  ما في رابط تنزيل رسمي"); return null; }
            for (int i = 0; i < files.Count; i++)
            {
                string cab = Path.Combine(dir, N(i) + ".cab"), to = Path.Combine(dir, N(i));
                if (!await CatalogFetcher.DownloadAsync(files[i], cab, MaxBytes, log, ct).ConfigureAwait(false)) { CatalogFetcher.TryDelete(cab); continue; }
                await CatalogFetcher.UnpackAsync(cab, to, ct).ConfigureAwait(false);
                infs.AddRange(await Task.Run(() => InfsFor(to, parts, log), ct).ConfigureAwait(false));
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException && !ct.IsCancellationRequested)
        { log.Write(LogKind.Warn, "  فشل التنزيل: " + e.Message); return null; }
        if (infs.Count == 0) { log.Write(LogKind.Warn, "  الحزمة ما فيها تعريف موقّع لهالجهاز: ما رح تتركّب"); return null; }
        log.Write(LogKind.Ok, "  ✔ بصمته مطابقة وموقّع من مايكروسوفت");
        return new Package(u, parts, infs);
    }

    /// <summary>The INF files that may be given to Windows: signed by Microsoft, for this Windows, naming the part, of its kind.</summary>
    internal static List<string> InfsFor(string dir, IReadOnlyList<PcPart> parts, IJobLog log)
    {
        var good = CatalogFetcher.SignedInfsFor(dir, AutoHeal.Keys(parts.SelectMany(p => p.Ids)), log);
        return good.Where(inf =>
        {
            string kind = PcParts.InfClass(File.ReadAllText(inf));
            return parts.Any(p => PcParts.SameKind(p, kind));
        }).ToList();
    }

    /// <summary>The names of the drivers Windows has now; null when it does not say.</summary>
    internal static HashSet<string>? StoreNames()
    {
        try
        {
            return Directory.EnumerateFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF"), "oem*.inf")
                .Select(f => Path.GetFileName(f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Installs one package, reads its parts back, and takes it out again when a part that worked no longer does.</summary>
    internal static async Task<(bool Ok, bool Restart)> PutAsync(Package p, IJobLog log)
    {
        log.Write(LogKind.Progress, "تثبيت: " + p.Update.Device + "…"
            + (p.Update.Class.Equals("Display", StringComparison.OrdinalIgnoreCase) ? " (الشاشة ممكن تسودّ كم ثانية، عادي)" : p.Update.Class.Equals("Net", StringComparison.OrdinalIgnoreCase) ? " (الإنترنت ممكن يفصل لحظة، عادي)" : string.Empty));
        var before = StoreNames();
        var worked = (await Task.Run(ReadParts).ConfigureAwait(false)).Where(x => x.Code == 0).ToDictionary(x => x.InstanceId, StringComparer.OrdinalIgnoreCase);
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool restart = false, taken = false;
        async Task PutInAsync(string inf)
        {
            var r = await ProcessRunner.RunAsync(Sys("pnputil.exe"), ["/add-driver", inf, "/install"], TimeSpan.FromMinutes(20), ProcessRunner.Oem, CancellationToken.None).ConfigureAwait(false);
            if (!InstallResult.PnpAddOk(r.ExitCode)) { log.Write(LogKind.Warn, "  ويندوز رفض " + Path.GetFileName(inf) + " (رمز " + N(r.ExitCode) + ")"); return; }
            taken = true;
            restart |= InstallResult.PnpNeedsRestart(r.ExitCode);
            // not known what was there before: then none counts as new, so none of the PC's own is ever taken out
            foreach (Match m in Published().Matches(string.Join('\n', r.Lines))) if (before?.Contains(m.Value) == false) added.Add(m.Value);
        }
        foreach (var inf in p.Infs) await PutInAsync(inf).ConfigureAwait(false);
        if (!taken) return (false, false);
        foreach (var inf in p.Extras ?? []) await PutInAsync(inf).ConfigureAwait(false);

        var after = await SettleAsync(p.Before, restart).ConfigureAwait(false);
        // Windows gives the new driver to every part it fits, not only to those on the list: a part that stopped working counts, whichever it is
        var broken = p.Before.Where(b => b.Code == 0 && after.GetValueOrDefault(b.InstanceId) is { Code: not (0 or 14) })
            .Concat((await Task.Run(ReadParts).ConfigureAwait(false)).Where(x => x.Code is not (0 or 14) && added.Contains(x.Inf) && worked.ContainsKey(x.InstanceId)).Select(x => worked[x.InstanceId]))
            .DistinctBy(b => b.InstanceId, StringComparer.OrdinalIgnoreCase).ToList();
        if (broken.Count > 0 && added.Count > 0)
        {
            log.Write(LogKind.Warn, "  " + broken[0].Name + " كان شغّال وصار فيه مشكلة (رمز " + N(DeviceProps.Part(broken[0].InstanceId)?.Code ?? 0) + "): عم رجّع القديم…");
            bool well = await TakeOutAsync(added, broken).ConfigureAwait(false);
            log.Write(well ? LogKind.Ok : LogKind.Bad, well ? "  رجع التعريف القديم والجهاز شغّال متل قبل"
                : "  رجّعت القديم بس الجهاز لسّا فيه مشكلة: أعد تشغيل الكمبيوتر. وإذا ضلّت، النسخة الاحتياطية موجودة ونقطة الاستعادة كمان");
            return (false, !well);
        }

        var now = p.Before.Select(b => (Was: b, Is: after.GetValueOrDefault(b.InstanceId))).ToList();
        if (now.Any(x => x.Is is { Code: 14 })) restart = true;
        if (now.Any(x => x.Is is { } a && (a.Code is 0 or 14) && (a.Version != x.Was.Version || a.Inf != x.Was.Inf)))
        {
            log.Write(LogKind.Ok, "  ✔ " + p.Update.Device + ": صار " + p.Update.NewVersion + (restart ? " (بيكمّل بعد إعادة التشغيل)" : " وشغّال"));
            return (true, restart);
        }
        if (restart) { log.Write(LogKind.Ok, "  ✔ انضاف، وبيشتغل بعد إعادة تشغيل الكمبيوتر"); return (true, true); }
        if (now.All(x => x.Is is { Code: 0 }))
        {
            log.Write(LogKind.Note, "  انضاف لويندوز، بس ويندوز خلّى التعريف الحالي لأنه أنسب لهالجهاز");
            return (true, false);
        }
        log.Write(LogKind.Warn, "  انثبّت، بس الجهاز لسّا فيه مشكلة" + (now.FirstOrDefault(x => x.Is is { Code: not 0 }).Is is { } s ? " (رمز " + N(s.Code) + ")" : string.Empty));
        if (p.Trial && added.Count > 0)
        {
            await TakeOutAsync(added, p.Before).ConfigureAwait(false);
            log.Write(LogKind.Info, "  شلته من ويندوز لأنه ما نفع");
        }
        return (false, false);
    }

    /// <summary>Takes a driver that was just added out of Windows, which then goes back to the one before. True when all its parts that worked before work.</summary>
    /// <param name="infs">Published names ("oem12.inf") that were not there before the install: never one of the PC's own.</param>
    internal static async Task<bool> TakeOutAsync(IEnumerable<string> infs, IReadOnlyList<PcPart> parts)
    {
        foreach (var inf in infs)
            await ProcessRunner.RunAsync(Sys("pnputil.exe"), ["/delete-driver", inf, "/uninstall", "/force"], TimeSpan.FromMinutes(5), ProcessRunner.Oem, CancellationToken.None).ConfigureAwait(false);
        foreach (var p in parts) if (DeviceProps.ParentId(p.InstanceId) is { } parent) DeviceProps.Reenumerate(parent);
        var worked = parts.Where(p => p.Code == 0).ToList();      // one that had a problem before has it again: nothing to wait for
        var back = await SettleAsync(worked, restart: false).ConfigureAwait(false);
        return worked.All(p => back.GetValueOrDefault(p.InstanceId) is { Code: 0 });
    }

    /// <summary>The parts once Windows is done with them: a graphics or network device is gone for some seconds meanwhile.</summary>
    private static async Task<Dictionary<string, PcPart?>> SettleAsync(IReadOnlyList<PcPart> parts, bool restart)
    {
        await Task.Run(() => DeviceProps.WaitInstalls(TimeSpan.FromSeconds(60))).ConfigureAwait(false);
        Dictionary<string, PcPart?> now = [];
        for (int i = 0; i < 30; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(i == 0 ? 2 : 1.5)).ConfigureAwait(false);
            now = parts.ToDictionary(p => p.InstanceId, p => DeviceProps.Part(p.InstanceId), StringComparer.OrdinalIgnoreCase);
            if (now.Values.All(x => x is { Code: 0 or 14 }) || restart && i >= 8) break;
        }
        return now;
    }
}
