using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Alyman.Core;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>A network driver on the stick, as its INF describes it for one Windows.</summary>
/// <param name="Ids">The cards it is for, whole IDs.</param>
public sealed record StickDriver(string Inf, string Folder, IReadOnlySet<string> Ids, DateTime Date, string Version);

/// <summary>A network card of this PC without a working driver, and the stick's drivers for it, best first.</summary>
public sealed record StickCard(PcPart Part, string Maker, bool? Wireless, IReadOnlyList<StickDriver> Drivers);

/// <summary>What the network of this PC looks like now.</summary>
/// <param name="Cds">USB adapters that still show themselves as a CD.</param>
public sealed record StickView(IReadOnlyList<StickCard> Missing, IReadOnlyList<PcPart> Working, IReadOnlyList<PcPart> Off, IReadOnlyList<PcPart> Cds);

/// <summary>
/// The customer's side of the network stick (see <see cref="NetStick"/>): finds the network cards Windows gave no driver
/// to, gives each the stick's best one, and writes down on the stick those it has nothing for. Nothing of the stick is
/// trusted: a driver is given to Windows only when Microsoft's signature on it holds on this PC.
/// </summary>
public static class NetStickDoctor
{
    /// <summary>Windows' own number for network cards.</summary>
    internal const string NetClass = "{4d36e972-e325-11ce-bfc1-08002be10318}";

    private const int MaxTries = 3;
    private const long MaxInf = 16L << 20;

    private static string N(long n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>The stick this program was started from, or null: then it is the ordinary program.</summary>
    public static string? StickOf(string? exe)
    {
        string? dir = exe is null ? null : Path.GetDirectoryName(exe);
        return dir is not null && File.Exists(Path.Combine(dir, NetStick.ManifestName)) && Directory.Exists(Path.Combine(dir, NetStick.DriversName)) ? dir : null;
    }

    public static IReadOnlyList<StickDriver> ReadDrivers(string stick, int build)
    {
        string root = Path.Combine(stick, NetStick.DriversName);
        if (!Directory.Exists(root)) return [];
        var found = new ConcurrentBag<StickDriver>();
        var files = Directory.EnumerateFiles(root, "*.inf", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6 })
            .Where(f => !f.Contains(".part" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList();      // left half written when the stick was pulled out
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 4 }, f =>
        {
            try
            {
                if (new FileInfo(f).Length > MaxInf) return;
                string text = File.ReadAllText(f);
                if (PcParts.InfClass(text) != NetClass || WindowsFit.IdsFor(text, build) is not { Count: > 0 } ids) return;
                var (date, version) = NetStick.DriverVersion(text);
                found.Add(new StickDriver(f, Path.GetDirectoryName(f)!, ids, date, version));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        });
        return found.ToList();
    }

    /// <summary>The stick's drivers for this card: the one that names it most exactly first, then the newest, as Windows chooses.</summary>
    public static IReadOnlyList<StickDriver> For(PcPart part, IReadOnlyList<StickDriver> drivers)
    {
        ArgumentNullException.ThrowIfNull(drivers);
        return drivers.Select(d => (Driver: d, Rank: NetStick.Rank(d.Ids, part))).Where(x => x.Rank is not null)
            .OrderBy(x => x.Rank).ThenByDescending(x => x.Driver.Date).ThenBy(x => x.Driver.Inf, StringComparer.OrdinalIgnoreCase).Select(x => x.Driver).ToList();
    }

    public static StickView Look(IReadOnlyList<PcPart> parts, IReadOnlyList<StickDriver> drivers)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var missing = new List<StickCard>();
        foreach (var p in parts)
        {
            if (PcParts.Need(p) != PartNeed.Missing) continue;
            var mine = For(p, drivers);
            if (mine.Count == 0 && !NetStick.LooksLikeNetwork(p)) continue;
            missing.Add(new StickCard(p, NetStick.MakerOf(p.Ids), NetStick.IsWireless(p), mine));
        }
        bool Card(PcPart p) => p.Class.Equals("Net", StringComparison.OrdinalIgnoreCase) && NetStick.CardIds(p.Ids).Count > 0;
        return new StickView(missing, parts.Where(p => p.Code == 0 && Card(p)).ToList(), parts.Where(p => p.Code == 22 && Card(p)).ToList(), parts.Where(NetStick.IsDriverCd).ToList());
    }

    /// <summary>Gives the card the stick's drivers, best first, until it works. Returns whether it does, and whether only after a restart.</summary>
    public static async Task<(bool Ok, bool Restart)> FixAsync(StickCard card, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(log);
        string name = card.Maker.Length > 0 ? card.Maker : card.Part.Name;
        int tries = 0;
        foreach (var d in card.Drivers)
        {
            ct.ThrowIfCancellationRequested();
            if (tries >= MaxTries) break;
            // the stick has been in other PCs: the signature is checked here, on this one
            if (!(await Task.Run(() => VendorSuiteStore.Verified(d.Folder), ct).ConfigureAwait(false)).Contains(d.Inf, StringComparer.OrdinalIgnoreCase))
            { log.Write(LogKind.Warn, "  " + Path.GetFileName(d.Folder) + ": توقيع مايكروسوفت عليه مش سليم، ما رح يتركّب. جدّد الفلاشة من كمبيوتر المحل"); continue; }
            tries++;
            log.Write(LogKind.Info, name + "  ·  " + d.Version + "  ·  " + Path.GetFileName(d.Folder));
            var update = new PcDriverUpdate(string.Empty, string.Empty, name, "Net", card.Maker, card.Part.Ids[0], d.Date, d.Version, 0, name, card.Part.Version, card.Part.Date, card.Part.Inf,
                DriverSource.Catalog, card.Part.Code, false, [card.Part.InstanceId]);
            var (ok, restart) = await PcCatalog.PutAsync(new PcCatalog.Package(update, [card.Part], [d.Inf]), log).ConfigureAwait(false);
            if (ok) return (true, restart);
        }
        if (tries == 0 && card.Drivers.Count == 0) log.Write(LogKind.Warn, name + "  ·  " + card.Part.Ids[0] + ": ما في تعريف إله عالفلاشة");
        return (false, false);
    }

    /// <summary>Writes the card down on the stick, so the shop's PC fetches its driver the next time. False when the stick cannot be written to.</summary>
    public static bool Remember(string stick, StickCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        try
        {
            var needs = NetStick.AddNeed(NetStickStore.ReadNeeds(stick), new StickNeed(card.Part.Name, CatalogFetcher.Build, card.Part.Ids, DateTime.Now, card.Drivers.Count > 0));
            NetStickStore.WriteText(Path.Combine(stick, NetStick.NeededName), NetStick.WriteNeeds(needs));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The same, and when that page does not answer (some networks block it) Microsoft's drivers library is asked.</summary>
    internal static async Task<bool> ReachableAsync(CancellationToken ct)
    {
        if (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable()) return false;
        if (await OnlineAsync(ct).ConfigureAwait(false)) return true;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(12));
            using var req = new HttpRequestMessage(HttpMethod.Head, DriverCatalog.SearchUrl("USB"));
            using var r = await CatalogFetcher.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested) { return false; }
    }

    /// <summary>Whether this PC reaches the internet: asks the page Windows itself asks.</summary>
    public static async Task<bool> OnlineAsync(CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(6));
            string s = await CatalogFetcher.Http.GetStringAsync(new Uri("http://www.msftconnecttest.com/connecttest.txt"), cts.Token).ConfigureAwait(false);
            return s.Contains("Microsoft Connect Test", StringComparison.Ordinal);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested) { return false; }
    }

    /// <summary>
    /// The rest of the PC's drivers once it is online: the same as «عرّف كل شي» gives the PC in the shop.
    /// What it needs meanwhile is in a temporary folder that is gone afterwards; only the drivers that were replaced stay,
    /// in a folder the log names.
    /// </summary>
    public static async Task<JobResult> RestAsync(IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string station = Path.Combine(windows, "Temp", "ALYMAN-NET-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(station);
            try
            {
                var pc = await AllDrivers.PcAsync(station, null, net: true, repair: false, () => { }, _ => { }, log, ct).ConfigureAwait(false);
                var left = await Task.Run(() => OneButton.Lacking(PcCatalog.ReadParts()).Where(p => p.Code != 0).ToList(), ct).ConfigureAwait(false);
                if (left.Count == 0) log.Write(LogKind.Ok, pc.Given == 0 ? "كل قطع الكمبيوتر معرّفة" : "✔ أخدت تعريفها " + N(pc.Given) + "، وما ضل شي بلا تعريف");
                else log.Write(LogKind.Warn, (pc.Given > 0 ? "أخدت تعريفها " + N(pc.Given) + " · " : string.Empty) + "ضل بلا تعريف: "
                    + string.Join("، ", left.Select(p => (p.Name.Length > 0 ? p.Name : "جهاز بلا اسم") + " (" + PcParts.OwnIds(p).FirstOrDefault() + ")").Take(6)));
                return new JobResult(left.Count == 0, pc.Result.RestartNeeded, []);
            }
            finally { KeepOld(Path.Combine(station, "Backups", "Drivers"), Path.GetPathRoot(windows)!, log); }      // also when it was stopped half way
        }
        finally { CatalogFetcher.TryDelete(station); }
    }

    private static void KeepOld(string olds, string drive, IJobLog log)
    {
        try
        {
            if (!Directory.Exists(olds) || !Directory.EnumerateFiles(olds, "*.inf", SearchOption.AllDirectories).Any()) return;
            string keep = Path.Combine(drive, "ALYMAN-OldDrivers", DateTime.Now.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(Path.GetDirectoryName(keep)!);
            Directory.Move(olds, keep);
            log.Write(LogKind.Info, "التعاريف القديمة يلي انبدّلت محفوظة بـ " + keep);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write(LogKind.Warn, "ما قدرت احفظ التعاريف القديمة: " + e.Message); }
    }

    /// <summary>The list of Wi-Fi networks beside the clock; Windows' settings page when that one does not open.</summary>
    public static bool OpenWifi()
    {
        foreach (var uri in new[] { "ms-availablenetworks:", "ms-settings:network-wifi" })
        {
            try { using var p = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); return true; }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException) { }
        }
        return false;
    }

    public static string Describe(StickView v) =>
        "بلا تعريف " + N(v?.Missing.Count ?? 0) + " (منها عالفلاشة " + N(v?.Missing.Count(m => m.Drivers.Count > 0) ?? 0) + ") · شغّال " + N(v?.Working.Count ?? 0) + " · مطفي " + N(v?.Off.Count ?? 0);
}
