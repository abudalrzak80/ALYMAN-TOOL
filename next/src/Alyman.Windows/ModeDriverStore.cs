using System.Globalization;
using System.Text.Json;
using Alyman.Core;
using Alyman.Core.Devices;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>One mode and whether Windows already has a driver that names it.</summary>
public sealed record ModeStatus(string Pack, string PackName, string Label, string HardwareId, bool Ready);

/// <summary>
/// "Prepare every mode": checks which phone modes already have a driver in the Windows driver store, and adds the
/// missing ones, from the shop's Drivers folder first (offline), else the newest Microsoft-signed package from the
/// Microsoft Update Catalog. Nothing is removed and no device needs to be connected.
/// </summary>
public static partial class ModeDriverStore
{
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>The USB IDs of every maker's driver in Windows, read when asked (an INF that did not change costs nothing).</summary>
    private static List<string> StoreInfs()
    {
        try { return StoredDrivers.Read().Select(d => d.UsbIds).Where(t => t.Length > 0).ToList(); }
        catch (IOException) { return []; }
    }

    private static bool InStore(List<string> store, string hardwareId)
    {
        var keys = AutoHeal.Keys([hardwareId]);
        return store.Any(t => AutoHeal.InfNames(t, keys));
    }

    public static IReadOnlyList<ModeStatus> Status()
    {
        var store = StoreInfs();
        return ModeDrivers.Packs.SelectMany(p => p.Modes.Select(m => new ModeStatus(p.Key, p.Name, m.Label, m.HardwareId, InStore(store, m.HardwareId)))).ToList();
    }

    /// <summary>Google's ADB/Fastboot interface: its WHQL package (from Microsoft) is the ADB driver bound to every brand.</summary>
    public const string GoogleAdb = @"USB\VID_18D1&PID_4EE7";

    /// <summary>
    /// Adds a driver for one hardware ID to the driver store: the vault and the Drivers folder first (offline, instant),
    /// then the newest Microsoft-signed package from the catalog. Returns where it came from.
    /// </summary>
    public static async Task<(WebOutcome Outcome, string Source)> AddAsync(string stationRoot, string hardwareId, bool web, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        var keys = AutoHeal.Keys([hardwareId]);
        var local = await LocalDrivers.FindAsync(stationRoot, keys, log, ct).ConfigureAwait(false);
        LocalDrivers.WarnIfUnsigned(local, log);
        bool fromVault = false, fromPc = false;
        var worked = new List<LocalInf>();
        int n = 0;
        foreach (var inf in local)
        {
            var r = await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), ["/add-driver", inf.Path, "/install"],
                TimeSpan.FromMinutes(3), ProcessRunner.Oem, ct).ConfigureAwait(false);
            if (InstallResult.PnpAddOk(r.ExitCode)) { n++; fromVault |= inf.Signature is not null; fromPc |= inf.OnPc; worked.Add(inf); }
        }
        if (n > 0)
        {
            if (fromPc) await Task.Run(() => LocalDrivers.Learn(stationRoot, worked, log, ct), ct).ConfigureAwait(false);
            return (WebOutcome.Fixed, fromVault ? "من خزنة اليمان" : fromPc ? "من أداة على الكمبيوتر" : "من مجلد Drivers");
        }
        return web ? await AddSignedAsync(stationRoot, hardwareId, log, ct).ConfigureAwait(false) : (WebOutcome.Offline, string.Empty);
    }

    /// <summary>The same from the internet only: a package signed by Microsoft, from the chip maker, Microsoft's library, Google or the phone maker.</summary>
    public static async Task<(WebOutcome Outcome, string Source)> AddSignedAsync(string stationRoot, string hardwareId, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        // Unisoc / Rockchip: Microsoft signed their drivers but has them in no library, so asking it first is only a wait
        if (SignedPackages.For([hardwareId]) is { } package
            && await SignedPackageStore.StageAsync(stationRoot, package, [hardwareId], log, ct).ConfigureAwait(false) == WebOutcome.Fixed)
            return (WebOutcome.Fixed, package.Name + "، موقّع من مايكروسوفت");
        log.Write(LogKind.Progress, "مكتبة مايكروسوفت: " + hardwareId + "…");
        var got = await CatalogFetcher.StageAsync(hardwareId, Path.Combine(stationRoot, "Drivers"), log, ct).ConfigureAwait(false);
        if (got == WebOutcome.Fixed) return (got, "موقّع من مايكروسوفت");
        // ADB / Fastboot / Recovery: Google publishes its own driver; the second official source
        if (hardwareId.Contains("VID_18D1", StringComparison.OrdinalIgnoreCase))
        {
            var google = await GoogleUsbStore.StageAsync(stationRoot, log, ct).ConfigureAwait(false);
            if (google == WebOutcome.Fixed) return (google, "من موقع Google الرسمي");
            if (got == WebOutcome.Offline && google != WebOutcome.Offline) got = google;
        }
        // Huawei / Honor: the maker's own suite carries WHQL drivers that the Microsoft catalog does not list
        if (VendorSuites.For([hardwareId]) is { } suite)
        {
            var maker = await VendorSuiteStore.StageAsync(stationRoot, suite, log, ct).ConfigureAwait(false);
            if (maker == WebOutcome.Fixed) return (maker, "من موقع " + suite.Name + " الرسمي");
            if (got == WebOutcome.Offline && maker != WebOutcome.Offline) got = maker;
        }
        return (got, string.Empty);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(&MI_[0-9A-F]{2})?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex HardwareId();

    public static bool IsHardwareId(string? id) => id is not null && HardwareId().IsMatch(id);

    /// <summary>One phone mode that was here a moment ago and has no driver: Windows gets one, for the next time it shows up.</summary>
    public static async Task<JobResult> StageOneAsync(string stationRoot, string hardwareId, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        log.Write(LogKind.Head, "تجهيز تعريف لجوال انفصل قبل ما يتعرّف");
        string who = PhoneModes.Identify(hardwareId)?.Label ?? UsbIds.Default.Describe(hardwareId) ?? hardwareId;
        log.Write(LogKind.Info, who + "  ·  " + hardwareId);
        if (InStore(await Task.Run(StoreInfs, ct).ConfigureAwait(false), hardwareId))
        { log.Write(LogKind.Ok, "تعريفه موجود بويندوز. التوصيلة الجاية بيشتغل"); return JobResult.Done(true); }
        var (got, source) = await AddAsync(stationRoot, hardwareId, web: true, log, ct).ConfigureAwait(false);
        if (got == WebOutcome.Fixed && !InStore(await Task.Run(StoreInfs, ct).ConfigureAwait(false), hardwareId)) got = WebOutcome.NotFound;
        if (got == WebOutcome.Fixed) { log.Write(LogKind.Ok, "✔ انضاف (" + source + "). وصّله مرة تانية بنفس الوضع: بيتعرّف من أول ثانية"); return JobResult.Done(true); }
        log.Write(LogKind.Info, got == WebOutcome.Offline ? "ما في إنترنت: وصّل الكمبيوتر بالإنترنت وعيد" : "ما في تعريف موقّع لهالوضع بالمصادر الرسمية"
            + (PhoneModes.Identify(hardwareId) is { BroughtBy: { Length: > 0 } tool } ? ": بيجي مع " + tool : string.Empty));
        return JobResult.Done(false);
    }

    /// <summary>The modes nobody publishes a driver for, with the day the internet was last asked: asking costs seconds for each.</summary>
    private static string AskedFile(string stationRoot) => Path.Combine(stationRoot, "logs", "Modes-Asked.json");

    private static readonly TimeSpan AskAgain = TimeSpan.FromDays(3);

    private static Dictionary<string, DateTime> ReadAsked(string stationRoot)
    {
        try
        {
            string file = AskedFile(stationRoot);
            return File.Exists(file) ? new(JsonSerializer.Deserialize<Dictionary<string, DateTime>>(File.ReadAllText(file)) ?? [], StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return new(StringComparer.OrdinalIgnoreCase); }
    }

    /// <summary>How the preparation of the modes went.</summary>
    /// <param name="Offline">The internet was not there for it.</param>
    public sealed record ModesOutcome(int Ready, int Added, IReadOnlyList<string> Missing, bool Offline)
    {
        public int All => Ready + Added + Missing.Count;
    }

    /// <param name="pack">A pack key from <see cref="ModeDrivers.Packs"/>, or null for all of them.</param>
    public static async Task<JobResult> PrepareAsync(string stationRoot, string? pack, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        var packs = pack is null ? ModeDrivers.Packs : ModeDrivers.Find(pack) is { } one ? [one] : [];
        if (packs.Count == 0) { log.Write(LogKind.Bad, "مجموعة غير معروفة"); return JobResult.Done(false); }
        var r = await RunAsync(stationRoot, packs, web: true, again: true, null, log, ct).ConfigureAwait(false);
        string driversDir = Path.Combine(stationRoot, "Drivers");
        Directory.CreateDirectory(driversDir);
        // some modes have no driver anywhere (the lines say which): what could be done was done
        return new JobResult(r.Missing.Count == 0 || r.Added > 0, false, [new JobLink("folder", driversDir, "افتح مجلد Drivers")]);
    }

    /// <summary>Every mode of every phone.</summary>
    /// <param name="again">Ask the internet also for a mode it had nothing for some days ago.</param>
    /// <param name="tell">Told how many are done, of how many.</param>
    public static Task<ModesOutcome> PrepareAllAsync(string stationRoot, bool web, bool again, Action<int, int>? tell, IJobLog log, CancellationToken ct) =>
        RunAsync(stationRoot, ModeDrivers.Packs, web, again, tell, log, ct);

    private static async Task<ModesOutcome> RunAsync(string stationRoot, IReadOnlyList<ModePack> packs, bool web, bool again, Action<int, int>? tell, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        log.Write(LogKind.Head, "تجهيز تعاريف أوضاع الجوال");
        log.Write(LogKind.Note, "كل تعريف بينحط بالنظام مسبقاً: الجوال بيتعرّف لحظة ما يدخل الوضع، حتى لو مش موصول هلأ");
        var store = await Task.Run(StoreInfs, ct).ConfigureAwait(false);
        var asked = ReadAsked(stationRoot);
        int ready = 0, added = 0, done = 0, all = packs.Sum(p => p.Modes.Count);
        var missing = new List<string>();
        bool offline = !web, wrote = false;

        foreach (var p in packs)
        {
            log.Write(LogKind.Head, "[ " + p.Name + " ]");
            foreach (var m in p.Modes)
            {
                ct.ThrowIfCancellationRequested();
                done++;
                if (InStore(store, m.HardwareId)) { ready++; log.Write(LogKind.Ok, "  " + m.Label + ": جاهز"); continue; }
                tell?.Invoke(done, all);

                bool lately = !again && asked.TryGetValue(m.HardwareId, out var when) && DateTime.UtcNow - when is var age && age >= TimeSpan.Zero && age < AskAgain;
                var (got, source) = await AddAsync(stationRoot, m.HardwareId, web: !offline && !lately, log, ct).ConfigureAwait(false);
                if (got == WebOutcome.Fixed)
                {
                    store = await Task.Run(StoreInfs, ct).ConfigureAwait(false);
                    if (InStore(store, m.HardwareId))
                    {
                        added++;
                        wrote |= asked.Remove(m.HardwareId);
                        log.Write(LogKind.Ok, "  " + m.Label + ": انضاف (" + source + ")");
                        continue;
                    }
                    got = WebOutcome.NotFound;       // a maker's whole package went in, but none of its drivers names this mode
                }
                missing.Add(p.Name + " · " + m.Label);
                if (lately) { log.Write(LogKind.Info, "  " + m.Label + ": ما حدا ناشر تعريف موقّع إله (انسأل من قريب)"); continue; }
                if (offline) continue;
                if (got == WebOutcome.Offline) { offline = true; log.Write(LogKind.Warn, "ما في إنترنت أو المكتبة محجوبة: بكمّل بالموجود بالمحل بس"); continue; }
                log.Write(LogKind.Info, "  " + m.Label + ": ما في تعريف موقّع بالمكتبة");
                if (got == WebOutcome.NotFound) { asked[m.HardwareId] = DateTime.UtcNow; wrote = true; }
            }
        }

        if (wrote)
        {
            try { SafeFile.Put(AskedFile(stationRoot), JsonSerializer.Serialize(asked)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Warn("أوضاع بلا تعريف منشور: " + e.Message); }
        }
        log.Write(LogKind.Ok, "جاهز من قبل " + N(ready) + " · انضاف " + N(added) + " · ناقص " + N(missing.Count));
        if (missing.Count > 0)
        {
            log.Write(LogKind.Note, "الناقص: " + string.Join("، ", missing));
            log.Write(LogKind.Note, "هدول بيجوا مع أداة الفلاش نفسها (SP Flash / QFIL / Research / Odin). حط مجلد التعريف أو ملف zip بـ Drivers\\Vault\\_Inbox واضغط «استورد للخزنة» بصفحة التعاريف، وبعدين أعد التجهيز");
        }
        return new ModesOutcome(ready, added, missing, offline);
    }
}
