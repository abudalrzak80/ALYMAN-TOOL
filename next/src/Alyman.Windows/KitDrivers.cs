using System.Collections.Concurrent;
using System.Globalization;
using Alyman.Core;
using Alyman.Core.Devices;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>
/// The old PC's drivers on another Windows (10 → 11). Putting all of them back would put old ones in the place of newer
/// ones, so only two kinds go in: for a part that has no driver now, and for things that are plugged in now and then
/// (a dongle, a box, a printer), which wait in Windows for their device. Only those Microsoft has signed.
/// </summary>
internal static class KitDrivers
{
    private const long MaxInf = 16L << 20;
    private const int MaxTries = 3;

    internal sealed record Found(string Inf, string Folder, IReadOnlySet<string> Ids, string Class, DateTime Date, string Version);

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>The drivers under a folder that this Windows can use.</summary>
    public static IReadOnlyList<Found> Read(string dir, int build)
    {
        var found = new ConcurrentBag<Found>();
        var files = Directory.EnumerateFiles(dir, "*.inf", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6 }).ToList();
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 4 }, f =>
        {
            try
            {
                if (new FileInfo(f).Length > MaxInf) return;
                string text = File.ReadAllText(f);
                if (WindowsFit.IdsFor(text, build) is not { Count: > 0 } ids) return;
                var (date, version) = NetStick.DriverVersion(text);
                found.Add(new Found(f, Path.GetDirectoryName(f)!, ids, PcParts.InfClass(text), date, version));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        });
        return found.OrderBy(f => f.Inf, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The drivers for this part: the one that names it most exactly first, then the newest, as Windows chooses.</summary>
    public static IReadOnlyList<Found> For(PcPart part, IReadOnlyList<Found> all)
    {
        var mine = PcParts.OwnIds(part).ToList();
        return all.Where(d => PcParts.SameKind(part, d.Class)).Select(d => (Driver: d, Rank: mine.FindIndex(d.Ids.Contains))).Where(x => x.Rank >= 0)
            .OrderBy(x => x.Rank).ThenByDescending(x => x.Driver.Date).ThenBy(x => x.Driver.Inf, StringComparer.OrdinalIgnoreCase).Select(x => x.Driver).ToList();
    }

    public static async Task<bool> PutBackAsync(string dir, IJobLog log, CancellationToken ct)
    {
        var all = await Task.Run(() => Read(dir, CatalogFetcher.Build), ct).ConfigureAwait(false);
        var signed = new ConcurrentDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        bool Signed(Found d) => signed.GetOrAdd(d.Folder, VendorSuiteStore.Verified).Contains(d.Inf, StringComparer.OrdinalIgnoreCase);
        bool restart = false;

        var missing = (await Task.Run(PcCatalog.ReadParts, ct).ConfigureAwait(false)).Where(p => PcParts.Need(p) == PartNeed.Missing).ToList();
        int put = 0;
        foreach (var part in missing)
        {
            int tries = 0;
            foreach (var d in For(part, all))
            {
                ct.ThrowIfCancellationRequested();
                if (tries >= MaxTries) break;
                if (!Signed(d)) continue;
                tries++;
                log.Write(LogKind.Info, "  " + part.Name + "  ·  " + d.Version + "  ·  " + Path.GetFileName(d.Folder));
                var update = new PcDriverUpdate(string.Empty, string.Empty, part.Name, part.Class, string.Empty, part.Ids.Count > 0 ? part.Ids[0] : string.Empty, d.Date, d.Version, 0, part.Name,
                    part.Version, part.Date, part.Inf, DriverSource.Catalog, part.Code, false, [part.InstanceId]);
                var (ok, again) = await PcCatalog.PutAsync(new PcCatalog.Package(update, [part], [d.Inf], Trial: true), log).ConfigureAwait(false);
                restart |= again;
                if (ok) { put++; break; }
            }
        }
        if (missing.Count == 0) log.Write(LogKind.Ok, "  كل قطع الكمبيوتر إلها تعريف: ما في داعي للقديم");
        else log.Write(put == missing.Count ? LogKind.Ok : LogKind.Note, "  قطع بلا تعريف: " + N(missing.Count) + "، رجع منها " + N(put)
            + (put < missing.Count ? ". الباقي بيجيبه Windows Update أو «افحص التعاريف»" : string.Empty));

        int waiting = 0, old = 0;
        foreach (var d in all.Where(d => KitRules.IsForPlugged(d.Ids)))
        {
            ct.ThrowIfCancellationRequested();
            if (!Signed(d)) { old++; continue; }
            var r = await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), ["/add-driver", d.Inf], TimeSpan.FromMinutes(3), ProcessRunner.Oem, ct).ConfigureAwait(false);
            if (InstallResult.PnpAddOk(r.ExitCode)) { waiting++; restart |= InstallResult.PnpNeedsRestart(r.ExitCode); }
        }
        if (waiting > 0) log.Write(LogKind.Ok, "  أجهزة بتنوصل وبتنشال (بوكسات، دونجلات، طابعات): " + N(waiting) + " تعريف ناطر جهازه");
        if (old > 0) log.Write(LogKind.Note, "  " + N(old) + " تعريف قديم توقيعه مو من مايكروسوفت: ما ضفته، لأن ويندوز 11 الجديد ما بيثق فيه. نصّب أداته الجديدة بداله");
        return restart;
    }
}
