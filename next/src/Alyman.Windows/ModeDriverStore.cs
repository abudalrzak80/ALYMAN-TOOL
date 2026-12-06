using System.Globalization;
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
public static class ModeDriverStore
{
    private static string WinDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
    private const long MaxInfBytes = 8 * 1024 * 1024;

    /// <summary>The text of every third-party INF in the driver store (oemNN.inf), read once per call.</summary>
    private static List<string> StoreInfs()
    {
        var texts = new List<string>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(Path.Combine(WinDir, "INF"), "oem*.inf"))
            {
                try { if (new FileInfo(f).Length <= MaxInfBytes) texts.Add(File.ReadAllText(f)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return texts;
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

    /// <summary>INF files in the shop's Drivers folder that name this hardware ID.</summary>
    private static List<string> LocalInfs(string driversDir, IReadOnlyList<string> keys, CancellationToken ct)
    {
        var hit = new List<string>();
        if (!Directory.Exists(driversDir)) return hit;
        foreach (var f in Directory.EnumerateFiles(driversDir, "*.inf", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
        {
            ct.ThrowIfCancellationRequested();
            try { if (new FileInfo(f).Length <= MaxInfBytes && AutoHeal.InfNames(File.ReadAllText(f), keys)) hit.Add(f); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return hit;
    }

    /// <param name="pack">A pack key from <see cref="ModeDrivers.Packs"/>, or null for all of them.</param>
    public static async Task<JobResult> PrepareAsync(string stationRoot, string? pack, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        var packs = pack is null ? ModeDrivers.Packs : ModeDrivers.Find(pack) is { } one ? [one] : [];
        if (packs.Count == 0) { log.Write(LogKind.Bad, "مجموعة غير معروفة"); return JobResult.Done(false); }
        string driversDir = Path.Combine(stationRoot, "Drivers");
        log.Write(LogKind.Head, "تجهيز تعاريف أوضاع الجوال");
        log.Write(LogKind.Note, "كل تعريف بينحط بالنظام مسبقاً: الجوال بيتعرّف لحظة ما يدخل الوضع، حتى لو مش موصول هلأ");
        var store = await Task.Run(StoreInfs, ct).ConfigureAwait(false);
        int ready = 0, added = 0;
        var missing = new List<string>();
        bool offline = false;

        foreach (var p in packs)
        {
            log.Write(LogKind.Head, "[ " + p.Name + " ]");
            foreach (var m in p.Modes)
            {
                ct.ThrowIfCancellationRequested();
                if (InStore(store, m.HardwareId)) { ready++; log.Write(LogKind.Ok, "  " + m.Label + ": جاهز"); continue; }

                // the shop's own copy first: works offline
                var keys = AutoHeal.Keys([m.HardwareId]);
                var local = await Task.Run(() => LocalInfs(driversDir, keys, ct), ct).ConfigureAwait(false);
                int n = 0;
                foreach (var inf in local)
                {
                    var r = await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), ["/add-driver", inf, "/install"],
                        TimeSpan.FromMinutes(3), ProcessRunner.Oem, ct).ConfigureAwait(false);
                    if (InstallResult.PnpAddOk(r.ExitCode)) n++;
                }
                if (n > 0) { added++; log.Write(LogKind.Ok, "  " + m.Label + ": انضاف من مجلد Drivers"); store = await Task.Run(StoreInfs, ct).ConfigureAwait(false); continue; }

                if (offline) { missing.Add(p.Name + " · " + m.Label); continue; }
                log.Write(LogKind.Progress, p.Name + " · " + m.Label + ": مكتبة مايكروسوفت…");
                var web = await CatalogFetcher.StageAsync(m.HardwareId, driversDir, log, ct).ConfigureAwait(false);
                if (web == WebOutcome.Fixed)
                {
                    added++;
                    log.Write(LogKind.Ok, "  " + m.Label + ": انضاف (موقّع من مايكروسوفت)");
                    store = await Task.Run(StoreInfs, ct).ConfigureAwait(false);
                    continue;
                }
                if (web == WebOutcome.Offline) { offline = true; log.Write(LogKind.Warn, "ما في إنترنت أو المكتبة محجوبة: بكمّل بالموجود بالمحل بس"); }
                else log.Write(LogKind.Info, "  " + m.Label + ": ما في تعريف موقّع بالمكتبة");
                missing.Add(p.Name + " · " + m.Label);
            }
        }

        log.Write(LogKind.Ok, "جاهز من قبل " + N(ready) + " · انضاف " + N(added) + " · ناقص " + N(missing.Count));
        if (missing.Count > 0)
        {
            log.Write(LogKind.Note, "الناقص: " + string.Join("، ", missing));
            log.Write(LogKind.Note, "هدول بيجوا مع أداة الفلاش نفسها (SP Flash / QFIL / Research / Odin). حط ملفاتهم بمجلد Drivers وأعد التجهيز، أو بيتسجّلوا للخزنة لاحقاً");
        }
        Directory.CreateDirectory(driversDir);
        return new JobResult(missing.Count == 0, false, [new JobLink("folder", driversDir, "افتح مجلد Drivers")]);
    }
}
