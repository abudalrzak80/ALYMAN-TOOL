using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Alyman.Core;
using Alyman.Core.Makers;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>What was found for some parts of the PC.</summary>
/// <param name="Parts">The parts it was asked about.</param>
/// <param name="Reached">False when neither the library nor Windows Update could be reached.</param>
public sealed record PcLook(IReadOnlyList<string> Parts, IReadOnlyList<PcDriverUpdate> Found, bool Reached);

/// <summary>
/// The whole PC's drivers, on any PC: asks Windows Update what it has for this PC and looks every part up in Microsoft's
/// drivers library (<see cref="PcCatalog"/>), then the PC maker's own site for what neither has (<see cref="MakerStore"/>),
/// compares each with the installed one, and installs only what the technician ticks, after a restore point and a backup of the drivers being replaced.
/// </summary>
public static partial class PcDriverUpdates
{
    private static IReadOnlyList<PcDriverUpdate> _last = [];

    /// <summary>True when the last scan went to its end: only then does an empty list mean that every driver is up to date.</summary>
    public static bool Scanned { get; private set; }

    /// <summary>The parts without a working driver that the last scan found nothing for, in any of the places.</summary>
    public static IReadOnlyList<string> Unserved { get; private set; } = [];

    /// <summary>The result of the last scan; the page picks from these by Id.</summary>
    public static IReadOnlyList<PcDriverUpdate> Last => Volatile.Read(ref _last);

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
    private static string Sys(string exe) => Path.Combine(Environment.SystemDirectory, exe);

    [GeneratedRegex(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$", RegexOptions.CultureInvariant)]
    private static partial Regex Guid();

    private static List<PcDriverUpdate> Search(IReadOnlyList<PcPart> parts, IJobLog log)
    {
        var sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session") ?? throw new IOException("Windows Update Agent غير موجود");
        dynamic session = Activator.CreateInstance(sessionType)!;
        dynamic found = session.CreateUpdateSearcher().Search("IsInstalled=0 and Type='Driver'");
        int count = (int)found.Updates.Count;
        var list = new List<PcDriverUpdate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < count; i++)
        {
            dynamic u = found.Updates[i];
            string updateId = Convert.ToString(u.Identity.UpdateID, CultureInfo.InvariantCulture) ?? string.Empty;
            if (!seen.Add(updateId)) continue;
            string hw = Convert.ToString(u.DriverHardwareID, CultureInfo.InvariantCulture) ?? string.Empty;
            string title = Convert.ToString(u.Title, CultureInfo.InvariantCulture) ?? string.Empty;
            object? when = u.DriverVerDate;
            long bytes = 0;
            try { bytes = Convert.ToInt64(u.MaxDownloadSize, CultureInfo.InvariantCulture); } catch (Exception e) when (e is InvalidCastException or FormatException or OverflowException) { }
            var its = parts.Where(d => AutoHeal.WuMatches(hw, d.Ids)).ToList();
            var dev = its.OrderByDescending(d => d.Code != 0).FirstOrDefault();
            list.Add(new PcDriverUpdate("u" + N(list.Count + 1), updateId, title,
                Convert.ToString(u.DriverClass, CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(u.DriverManufacturer, CultureInfo.InvariantCulture) ?? string.Empty,
                hw, when is DateTime t ? t : (DateTime?)null, PcDrivers.VersionFromTitle(title), bytes,
                dev is null ? string.Empty : dev.Name.Length > 0 ? dev.Name : title, dev?.Version ?? string.Empty, dev?.Date, dev?.Inf ?? string.Empty,
                DriverSource.WindowsUpdate, dev?.Code ?? 0, dev is not null && PcParts.Need(dev) == PartNeed.Generic, its.Select(d => d.InstanceId).ToList()));
        }
        log.Write(LogKind.Info, "ويندوز أبديت عنده " + N(list.Count) + " تعريف لهالكمبيوتر");
        return list;
    }

    // the agent cannot be interrupted once it searches; a stop leaves it to finish quietly in the background
    private static Task<List<PcDriverUpdate>?> FromUpdateAsync(IReadOnlyList<PcPart> parts, IJobLog log, CancellationToken ct) =>
        WindowsUpdateDrivers.InBackground(() => WindowsUpdateDrivers.WithDriverSearch<List<PcDriverUpdate>?>(() => Search(parts, log), null, log), log, ct);

    /// <summary>
    /// What there is for just these parts. The library is asked first and answers in seconds; Windows Update, which takes
    /// minutes, and the PC maker's site only for what it does not have. The list of the full scan is left as it is.
    /// </summary>
    public static async Task<PcLook> LookAsync(IReadOnlyList<PcPart> parts, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(log);
        var ids = parts.Select(p => p.InstanceId).ToList();
        if (parts.Count == 0) return new PcLook(ids, [], true);
        log.Write(LogKind.Progress, "سؤال مكتبة تعاريف مايكروسوفت عن " + N(parts.Count) + " قطعة…");
        var library = await PcCatalog.ScanAsync(parts, log, ct).ConfigureAwait(false);
        var found = library?.Found ?? [];
        var open = MakerPackages.Open(parts, found, general: true);
        if (open.Count == 0) return new PcLook(ids, found, true);
        log.Write(LogKind.Progress, "سؤال ويندوز أبديت عن " + N(open.Count) + " ما إلها شي بالمكتبة (ممكن ياخد دقيقة أو دقيقتين)…");
        var update = await FromUpdateAsync(open, log, ct).ConfigureAwait(false);
        if (library is null && update is null) return new PcLook(ids, [], false);
        found = PcDrivers.Merge(update ?? [], found);
        return new PcLook(ids, PcDrivers.Sorted([.. found, .. await MakerStore.ScanAsync(parts, found, library is { Unanswered: 0 } && update is not null, log, ct).ConfigureAwait(false)]), true);
    }

    public static async Task<JobResult> ScanAsync(IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        log.Write(LogKind.Head, "فحص تعاريف الكمبيوتر كاملة");
        Scanned = false;
        Unserved = [];
        Volatile.Write(ref _last, []);
        var parts = await Task.Run(PcCatalog.ReadParts, ct).ConfigureAwait(false);
        log.Write(LogKind.Info, N(parts.Count) + " جهاز بالكمبيوتر");
        log.Write(LogKind.Progress, "سؤال مكتبة تعاريف مايكروسوفت عن كل قطعة، وويندوز أبديت سوا (ممكن ياخد دقيقة أو دقيقتين)…");
        var updates = FromUpdateAsync(parts, log, ct);
        var library = PcCatalog.ScanAsync(parts, log, ct);
        await Task.WhenAll(updates, library).ConfigureAwait(false);
        var fromUpdate = await updates.ConfigureAwait(false);
        var fromLibrary = await library.ConfigureAwait(false);
        if (fromUpdate is null && fromLibrary is null) { log.Write(LogKind.Bad, "ما قدرت أوصل لويندوز أبديت ولا لمكتبة مايكروسوفت: تأكد من الإنترنت"); return JobResult.Done(false); }
        if (fromUpdate is null) log.Write(LogKind.Warn, "ويندوز أبديت ما ردّ (يمكن خدمته مطفية). النتيجة من مكتبة مايكروسوفت بس");
        if (fromLibrary is null) log.Write(LogKind.Warn, "مكتبة مايكروسوفت ما ردّت. النتيجة من ويندوز أبديت بس");
        var found = PcDrivers.Merge(fromUpdate ?? [], fromLibrary?.Found ?? []);
        Scanned = fromUpdate is not null && fromLibrary is { Unanswered: 0 };
        Volatile.Write(ref _last, found);      // stays when the maker's site makes trouble
        found = PcDrivers.Sorted([.. found, .. await MakerStore.ScanAsync(parts, found, Scanned, log, ct).ConfigureAwait(false)]);
        Volatile.Write(ref _last, found);
        Unserved = PcDrivers.LeftOut(parts, found).Select(p => (p.Name.Length > 0 ? p.Name : "جهاز بلا اسم") + " (" + PcParts.OwnIds(p).FirstOrDefault() + ")").ToList();

        foreach (var u in found)
        {
            var kind = u.Advice switch { UpdateAdvice.Recommended => LogKind.Ok, UpdateAdvice.Risky => LogKind.Warn, _ => LogKind.Info };
            log.Write(kind, (u.Device.Length > 0 ? u.Device : u.Title) + "  ·  " + u.ClassName + "  ·  " + u.Why);
        }
        int rec = found.Count(u => u.Advice == UpdateAdvice.Recommended);
        if (found.Count == 0 && !Scanned) log.Write(LogKind.Warn, "ما لقيت شي أحدث لحد هلّق، بس الفحص ما كمل: جرّب مرة تانية");
        else if (found.Count > 0 || Unserved.Count == 0) log.Write(found.Count == 0 ? LogKind.Ok : LogKind.Note, found.Count == 0
            ? "كل تعاريف الكمبيوتر محدّثة حسب ويندوز أبديت ومكتبة مايكروسوفت"
            : "مستحسن " + N(rec) + " · اختياري " + N(found.Count(u => u.Advice == UpdateAdvice.Optional)) + " · بحذر " + N(found.Count(u => u.Advice == UpdateAdvice.Risky)) + ". اختار من القائمة واكبس «ثبّت المحدد»");
        if (Unserved.Count > 0) log.Write(LogKind.Warn, "ما لقيت تعريف لـ " + N(Unserved.Count) + ": " + string.Join(" · ", Unserved.Take(6)) + (Unserved.Count > 6 ? "…" : string.Empty));
        var links = PcDrivers.VendorLinks(PcInfo.Read()).Select(l => new JobLink("url", l.Url, l.Label)).ToList();
        return new JobResult(true, false, links);
    }

    /// <summary>Restore point, backup of each driver being replaced, then download and install, each from its own source.</summary>
    public static async Task<JobResult> InstallAsync(string stationRoot, IReadOnlyList<PcDriverUpdate> chosen, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        ArgumentNullException.ThrowIfNull(log);
        log.Write(LogKind.Head, "تحديث تعاريف الكمبيوتر: " + N(chosen.Count));
        log.Write(LogKind.Progress, "نقطة استعادة للنظام…");
        bool restore = await Task.Run(() => DriverCleanStore.RestorePoint("ALYMAN - قبل تحديث التعاريف"), ct).ConfigureAwait(false);
        log.Write(restore ? LogKind.Ok : LogKind.Warn, restore
            ? "طلبت نقطة استعادة من ويندوز (إذا في وحدة من أقل من 24 ساعة، بيكتفي فيها)"
            : "ما انعملت نقطة استعادة (ممكن تكون مطفأة). النسخة الاحتياطية للتعاريف القديمة بتنعمل بكل الأحوال");

        string backup = Path.Combine(stationRoot, "Backups", "Drivers", "_BeforeUpdate_" + DateTime.Now.ToString("yyyy-MM-dd_HHmm", CultureInfo.InvariantCulture));
        var readme = new List<string> { "ALYMAN - التعاريف القديمة قبل التحديث  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            "للإرجاع: مدير الأجهزة ← الجهاز ← Roll Back Driver، أو كبسة يمين على ملف .inf ← Install", string.Empty };
        // one package can replace the drivers of several devices
        var olds = await Task.Run(() => chosen.Select(u => (Update: u, Infs: (u.Parts ?? []).Select(p => DeviceProps.Part(p)?.Inf ?? string.Empty).Append(u.CurrentInf)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList())).ToList(), ct).ConfigureAwait(false);
        foreach (var inf in olds.SelectMany(o => o.Infs).Where(i => i.StartsWith("oem", StringComparison.OrdinalIgnoreCase) && i.EndsWith(".inf", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            string to = Path.Combine(backup, Path.GetFileNameWithoutExtension(inf));
            Directory.CreateDirectory(to);
            await ProcessRunner.RunAsync(Sys("pnputil.exe"), ["/export-driver", inf, to], TimeSpan.FromMinutes(2), ProcessRunner.Oem, ct).ConfigureAwait(false);
            bool saved = Directory.EnumerateFiles(to, "*.inf", SearchOption.AllDirectories).Any();
            readme.Add((saved ? "SAVED    " : "FAILED   ") + inf + "  " + string.Join(" / ", olds.Where(o => o.Infs.Contains(inf, StringComparer.OrdinalIgnoreCase)).Select(o => o.Update.Device)));
            log.Write(saved ? LogKind.Ok : LogKind.Warn, (saved ? "نسخة احتياطية: " : "ما انحفظت نسخة من: ") + inf);
        }
        if (Directory.Exists(backup)) await File.WriteAllLinesAsync(Path.Combine(backup, "READ-ME.txt"), readme, new UTF8Encoding(true), ct).ConfigureAwait(false);

        // told from Windows Update's own thread too, which goes on after a stop
        var how = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        void Told(PcDriverUpdate u, bool well) => how[u.UpdateId] = well;
        try
        {
            var (ok, bad, reboot) = await FromEachAsync(stationRoot, chosen, Told, log, ct).ConfigureAwait(false);
            log.Write(bad == 0 ? LogKind.Ok : LogKind.Warn, "انثبّت " + N(ok) + " · ما انثبّت " + N(bad));
            if (reboot) log.Write(LogKind.Note, "يلزم إعادة تشغيل الكمبيوتر لإكمال التثبيت");
            JobLink[] links = Directory.Exists(backup) ? [new JobLink("folder", backup, "افتح النسخة الاحتياطية للتعاريف القديمة")] : [];
            return new JobResult(bad == 0 && ok > 0, reboot, links);
        }
        finally { Volatile.Write(ref _last, PcDrivers.AfterInstall(Last, how)); }      // also when it was stopped half way
    }

    /// <summary>Downloads and installs, each from its own source.</summary>
    private static async Task<(int Ok, int Bad, bool Restart)> FromEachAsync(string stationRoot, IReadOnlyList<PcDriverUpdate> chosen, Action<PcDriverUpdate, bool> told, IJobLog log, CancellationToken ct)
    {
        int ok = 0, bad = 0;
        bool reboot = false;
        var fromUpdate = chosen.Where(u => u.Source == DriverSource.WindowsUpdate).ToList();
        if (fromUpdate.Count > 0)
        {
            var ids = fromUpdate.Select(u => u.UpdateId).Where(i => Guid().IsMatch(i)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            log.Write(LogKind.Head, "من ويندوز أبديت: " + N(fromUpdate.Count));
            log.Write(LogKind.Progress, "تنزيل وتثبيت من ويندوز أبديت (حسب الحجم والإنترنت)…");
            var r = await WindowsUpdateDrivers.InBackground(() => WindowsUpdateDrivers.WithDriverSearch(() => Install(ids, fromUpdate, told, log), ((int, int, bool)?)null, log), log, ct)
                .ConfigureAwait(false);
            if (r is var (good, not, again)) { ok += good; bad += not; reboot |= again; }
            else { bad += fromUpdate.Count; log.Write(LogKind.Bad, "ويندوز أبديت ما قبل الطلب"); }
        }
        var fromLibrary = chosen.Where(u => u.Source == DriverSource.Catalog).ToList();
        if (fromLibrary.Count > 0)
        {
            log.Write(LogKind.Head, "من مكتبة مايكروسوفت: " + N(fromLibrary.Count));
            // a network driver that was just installed cuts the internet for some seconds
            if (fromUpdate.Any(u => u.Class.Equals("Net", StringComparison.OrdinalIgnoreCase))) await CatalogFetcher.WaitOnlineAsync(TimeSpan.FromSeconds(60), ct).ConfigureAwait(false);
            var (good, not, again) = await PcCatalog.InstallAsync(stationRoot, fromLibrary, log, ct, told).ConfigureAwait(false);
            ok += good; bad += not; reboot |= again;
        }

        var fromMaker = chosen.Where(u => u.Source == DriverSource.Maker).ToList();
        if (fromMaker.Count > 0)
        {
            log.Write(LogKind.Head, "من موقع " + fromMaker[0].Manufacturer + " الرسمي: " + N(fromMaker.Count));
            if (chosen.Any(u => u.Source != DriverSource.Maker && u.Class.Equals("Net", StringComparison.OrdinalIgnoreCase))) await CatalogFetcher.WaitOnlineAsync(TimeSpan.FromSeconds(60), ct).ConfigureAwait(false);
            using var maker = new MakerStore(stationRoot);
            var (good, not, again) = await maker.InstallAsync(fromMaker, log, ct, told).ConfigureAwait(false);
            ok += good; bad += not; reboot |= again;
        }

        return (ok, bad, reboot);
    }

    private static (int Ok, int Bad, bool Reboot) Install(List<string> ids, List<PcDriverUpdate> chosen, Action<PcDriverUpdate, bool> told, IJobLog log)
    {
        if (ids.Count == 0) return (0, chosen.Count, false);
        var sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session") ?? throw new IOException("Windows Update Agent غير موجود");
        var collType = Type.GetTypeFromProgID("Microsoft.Update.UpdateColl") ?? throw new IOException("Windows Update Agent غير موجود");
        dynamic session = Activator.CreateInstance(sessionType)!;
        dynamic want = Activator.CreateInstance(collType)!;
        // ids are GUIDs from Windows Update itself (checked above), so the criteria cannot be anything else
        dynamic found = session.CreateUpdateSearcher().Search(string.Join(" or ", ids.Select(i => "UpdateID='" + i + "'")));
        int count = (int)found.Updates.Count;
        for (int i = 0; i < count; i++)
        {
            dynamic u = found.Updates[i];
            if (!(bool)u.EulaAccepted) u.AcceptEula();
            want.Add(u);
        }
        int n = (int)want.Count;
        if (n == 0) { log.Write(LogKind.Warn, "التعاريف ما عادت معروضة بويندوز أبديت: افحص من جديد"); return (0, chosen.Count, false); }

        dynamic downloader = session.CreateUpdateDownloader();
        downloader.Updates = want;
        downloader.Download();
        dynamic installer = session.CreateUpdateInstaller();
        installer.Updates = want;
        dynamic result = installer.Install();
        int ok = 0, bad = 0;
        for (int i = 0; i < n; i++)
        {
            string title = Convert.ToString(want[i].Title, CultureInfo.InvariantCulture) ?? string.Empty;
            string updateId = Convert.ToString(want[i].Identity.UpdateID, CultureInfo.InvariantCulture) ?? string.Empty;
            int code = (int)result.GetUpdateResult(i).ResultCode;   // 2 succeeded, 3 succeeded with errors
            if (chosen.FirstOrDefault(c => c.UpdateId.Equals(updateId, StringComparison.OrdinalIgnoreCase)) is { } mine) told(mine, code is 2 or 3);
            if (code is 2 or 3) { ok++; log.Write(LogKind.Ok, "✔ " + title); }
            else { bad++; log.Write(LogKind.Bad, "✗ " + title + " (النتيجة " + N(code) + ")"); }
        }
        return (ok, bad + Math.Max(0, chosen.Count - n), (bool)result.RebootRequired);
    }
}
