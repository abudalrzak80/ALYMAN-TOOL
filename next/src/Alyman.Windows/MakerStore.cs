using System.Globalization;
using System.Security.Cryptography;
using Alyman.Core;
using Alyman.Core.Drivers;
using Alyman.Core.Makers;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>
/// Drivers from the PC maker's own site, for the parts Microsoft has nothing for. A maker's package is a program: it is
/// never run. It is downloaded, checked against the sum in the maker's list (where it has one), opened here like an archive, and only the
/// drivers inside it that name the part and that Microsoft signed are given to Windows. What it opened stays until the
/// end of the repair, because one package often serves several parts.
/// </summary>
public sealed class MakerStore(string stationRoot) : IDisposable
{
    private sealed record Inf(string Path, string Text);

    private readonly string _root = Path.Combine(stationRoot, "Temp", "Maker-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly Dictionary<Uri, IReadOnlyList<Inf>?> _open = [];
    private readonly Dictionary<string, bool> _signed = new(StringComparer.OrdinalIgnoreCase);
    private int _folders;

    private static string N(long n) => n.ToString(CultureInfo.InvariantCulture);

    public void Dispose() => CatalogFetcher.TryDelete(_root);

    // ---------- looking ----------

    /// <summary>What the maker's site has for the parts that nothing was found for so far.</summary>
    /// <param name="general">Whether Microsoft's library answered for every part.</param>
    public static async Task<IReadOnlyList<PcDriverUpdate>> ScanAsync(IReadOnlyList<PcPart> parts, IReadOnlyList<PcDriverUpdate> found, bool general, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        var open = MakerPackages.Open(parts, found, general);
        if (open.Count == 0) return [];
        var model = MakerSite.Model();
        if (model.Maker == PcMaker.None) return [];
        log.Write(LogKind.Progress, N(open.Count) + " قطعة ما إلها شي عند مايكروسوفت: عم دوّر بموقع " + model.MakerName + " الرسمي (" + model.Name + ")…");
        if (await MakerSite.PackagesAsync(model, log, ct).ConfigureAwait(false) is not { } all) return [];
        if (all.Count == 0) { log.Write(LogKind.Info, "  " + model.MakerName + " ما ناشرة قائمة تعاريف لهالموديل"); return []; }
        var offers = await Task.Run(() => MakerPackages.Offers(open, all, CatalogFetcher.Build), ct).ConfigureAwait(false);
        log.Write(LogKind.Info, "  " + model.MakerName + " عندها " + N(all.Count) + " حزمة لهالموديل، منها " + N(offers.Count) + " للقطع الناقصة");
        return offers;
    }

    // ---------- installing ----------

    /// <summary>Gives one part that has no working driver the maker's one for it.</summary>
    /// <param name="check">Reads the part again: its problem code, null when it is gone.</param>
    public async Task<(WebOutcome Outcome, bool Restart)> FixAsync(PcModel model, PcPart part, Func<Task<int?>> check, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(log);
        if (await MakerSite.PackagesAsync(model, log, ct).ConfigureAwait(false) is not { } all) return (WebOutcome.Failed, false);
        if (all.Count == 0) { log.Write(LogKind.Info, "  " + model.MakerName + " ما ناشرة قائمة تعاريف لهالموديل"); return (WebOutcome.NotFound, false); }
        if (MakerPackages.For(part, all, CatalogFetcher.Build).Count == 0) { log.Write(LogKind.Info, "  " + model.MakerName + " ما عندها شي لهالقطعة بالذات"); return (WebOutcome.NotFound, false); }
        var (good, restart) = await GiveAsync([part], all, log, ct).ConfigureAwait(false);
        if (good.Count > 0 && restart) return (WebOutcome.Fixed, true);      // Windows finishes it at the next start
        return (await check().ConfigureAwait(false) switch { null => WebOutcome.Gone, 0 => WebOutcome.Fixed, _ => WebOutcome.Failed }, restart);
    }

    /// <summary>Installs what was picked from the list, the network's driver last: its installation cuts the internet for a moment.</summary>
    /// <param name="told">Told how each one went.</param>
    public async Task<(int Ok, int Bad, bool Restart)> InstallAsync(IReadOnlyList<PcDriverUpdate> chosen, IJobLog log, CancellationToken ct, Action<PcDriverUpdate, bool>? told = null)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        ArgumentNullException.ThrowIfNull(log);
        if (await MakerSite.PackagesAsync(MakerSite.Model(), log, ct).ConfigureAwait(false) is not { } all) return (0, chosen.Count, false);
        int ok = 0, bad = 0;
        bool restart = false;
        foreach (var u in chosen.OrderBy(u => u.Class.Equals("Net", StringComparison.OrdinalIgnoreCase) ? 1 : 0))
        {
            ct.ThrowIfCancellationRequested();
            // the parts as they are now: an earlier package may have served them already
            var parts = (u.Parts ?? []).Select(DeviceProps.Part).OfType<PcPart>().ToList();
            if (parts.Count == 0) { log.Write(LogKind.Warn, u.Device + ": الجهاز ما عاد موصول"); bad++; continue; }
            var need = parts.Where(p => PcParts.Need(p) is PartNeed.Missing or PartNeed.Generic).ToList();
            if (need.Count == 0) { log.Write(LogKind.Ok, "  ✔ " + u.Device + ": اشتغل مع الحزمة يلي قبل"); told?.Invoke(u, true); ok++; continue; }
            var (good, again) = await GiveAsync(need, all, log, ct).ConfigureAwait(false);
            restart |= again;
            told?.Invoke(u, good.Count > 0);
            if (good.Count > 0) ok++; else bad++;
            if (good.Count > 0 && good.Count < need.Count)
                log.Write(LogKind.Warn, "  ضلّ بلا تعريف: " + string.Join(" · ", need.Where(p => !good.Contains(p.InstanceId)).Select(p => p.Name).Distinct(StringComparer.Ordinal).Take(5)));
        }
        return (ok, bad, restart);
    }

    /// <summary>Goes through the packages for each part until one works. A package that is open is asked for all the parts still waiting.</summary>
    /// <returns>The parts that have their driver now.</returns>
    private async Task<(HashSet<string> Good, bool Restart)> GiveAsync(IReadOnlyList<PcPart> parts, IReadOnlyList<MakerPackage> all, IJobLog log, CancellationToken ct)
    {
        int build = CatalogFetcher.Build;
        var good = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var over = new HashSet<string>(StringComparer.OrdinalIgnoreCase);      // worked before, and the new driver did not suit it: left as it was
        bool restart = false;
        foreach (var part in parts)
        {
            var tries = new MakerTries(MakerPackages.Worth(part, all, build));
            while (!good.Contains(part.InstanceId) && !over.Contains(part.InstanceId) && tries.Next() is { } p)
            {
                ct.ThrowIfCancellationRequested();
                if (await OpenAsync(p, log, ct).ConfigureAwait(false) is not { } infs) continue;
                var mine = await Task.Run(() => Choose(infs, part, build), ct).ConfigureAwait(false);
                if (mine.Drivers.Count == 0)
                {
                    log.Write(LogKind.Info, mine.Named ? "    فيها تعريفه بس لنسخة ويندوز غير نسختك، أو بلا توقيع مايكروسوفت" : "    ما فيها تعريف لهالقطعة بالذات");
                    if (!mine.Named) tries.NotForPart(p);
                    continue;
                }
                var others = parts.Where(x => x != part && !good.Contains(x.InstanceId) && !over.Contains(x.InstanceId)).ToList();
                var fits = await Task.Run(() => others.Select(x => (Part: x, Choice: Choose(infs, x, build))).Where(x => x.Choice.Drivers.Count > 0).Prepend((Part: part, Choice: mine)).ToList(), ct).ConfigureAwait(false);
                var drivers = fits.SelectMany(f => f.Choice.Drivers).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var extras = fits.SelectMany(f => f.Choice.Extras).Distinct(StringComparer.OrdinalIgnoreCase).Except(drivers, StringComparer.OrdinalIgnoreCase).ToList();
                log.Write(LogKind.Ok, p.Sum.Length > 0 ? "  ✔ بصمة الحزمة مطابقة، والتعريف جوّاها موقّع من مايكروسوفت"
                    : "  ✔ التعريف جوّاها موقّع من مايكروسوفت (" + PcModels.NameOf(p.Maker) + " ما ناشرة بصمة لهالحزمة، فالاعتماد على هالتوقيع)");
                string version = NetStick.DriverVersion(infs.First(i => i.Path == drivers[0]).Text).Version;
                var update = MakerPackages.Offer(p, fits.Select(f => f.Part).ToList());
                var (put, again) = await PcCatalog.PutAsync(new PcCatalog.Package(version.Length > 0 ? update with { NewVersion = version } : update, fits.Select(f => f.Part).ToList(), drivers, extras, Trial: true), log).ConfigureAwait(false);      // never stopped half way
                restart |= again;
                foreach (var (x, _) in fits)
                {
                    if (put && (again || DeviceProps.Part(x.InstanceId) is { Code: 0 or 14 })) good.Add(x.InstanceId);
                    else if (x.Code == 0) over.Add(x.InstanceId);
                }
            }
        }
        return (good, restart);
    }

    private InfChoice Choose(IReadOnlyList<Inf> infs, PcPart part, int build) => MakerInfs.Choose(infs.Select(i => (i.Path, i.Text)), [part], build, IsSigned);

    private bool IsSigned(string inf, string text)
    {
        if (_signed.TryGetValue(inf, out bool known)) return known;
        var cats = DriverCatalog.InfCatalogs(text);
        string folder = Path.GetDirectoryName(inf)!;
        return _signed[inf] = cats.Count > 0 && cats.All(c => CatalogSignature.IsMicrosoftSigned(Path.Combine(folder, c)));
    }

    /// <summary>Room for the package, what is in it, and Windows' own copy; what was opened before makes room when it has to.</summary>
    private bool Fits(long bytes)
    {
        bool Free()
        {
            try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_root))!).AvailableFreeSpace > bytes * 5 + (1L << 30); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return true; }
        }
        if (Free()) return true;
        CatalogFetcher.TryDelete(_root);
        _open.Clear();
        _signed.Clear();
        return Free();
    }

    /// <summary>Downloads, checks and opens a package: its INF files; null when it cannot be used.</summary>
    private async Task<IReadOnlyList<Inf>?> OpenAsync(MakerPackage p, IJobLog log, CancellationToken ct)
    {
        if (_open.TryGetValue(p.Url, out var had)) return had;
        log.Write(LogKind.Info, "↓ " + PcModels.NameOf(p.Maker) + ": " + p.Title + "  ·  " + p.Version + "  ·  " + N(Math.Max(1, p.Bytes >> 20)) + " MB");
        if (!Fits(p.Bytes)) { log.Write(LogKind.Bad, "  ما في مساحة كافية على القرص لهالحزمة"); return null; }
        string dir = Path.Combine(_root, N(_folders++)), exe = Path.Combine(dir, "package.bin"), x = Path.Combine(dir, "x");
        IReadOnlyList<Inf>? infs = null;
        try
        {
            Directory.CreateDirectory(dir);
            if (await DownloadAsync(p, exe, log, ct).ConfigureAwait(false))
            {
                log.Write(LogKind.Progress, "  فتح الحزمة…");
                infs = await Task.Run(() => UnpackAsync(exe, x, ct), ct).ConfigureAwait(false);
            }
        }
        // the last three: a package without a sum may be damaged in any way, and must never end the repair of the other parts
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException
            or OverflowException or ArgumentException or IndexOutOfRangeException or OperationCanceledException && !ct.IsCancellationRequested)
        { log.Write(LogKind.Warn, "  ما مشي حالها: " + e.Message); }
        CatalogFetcher.TryDelete(infs is null ? dir : exe);
        return _open[p.Url] = infs;
    }

    private static async Task<bool> DownloadAsync(MakerPackage p, string to, IJobLog log, CancellationToken ct)
    {
        for (int i = 0; ; i++)
        {
            try
            {
                return await CatalogFetcher.DownloadAsync(p.Url, u => MakerPackages.IsTrusted(p.Maker, u), p.Sum.Length == 40 ? HashAlgorithmName.SHA1 : HashAlgorithmName.SHA256,
                    p.Sum.Length > 0 ? Convert.FromHexString(p.Sum) : null, to, MakerPackages.MaxBytes, log, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (i < 2 && !ct.IsCancellationRequested && MakerSite.Passing(e)) { await Task.Delay(TimeSpan.FromSeconds(4 * (i + 1)), ct).ConfigureAwait(false); }
        }
    }

    private static async Task<IReadOnlyList<Inf>?> UnpackAsync(string exe, string to, CancellationToken ct)
    {
        string? cab = null;
        using (var s = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
        {
            var pack = MakerFile.Find(s);
            if (pack.Kind == PackKind.None) throw new InvalidDataException("نوع حزمة ما بعرفه");
            if (pack.Kind == PackKind.Cab) MakerFile.CarveCab(s, pack, cab = exe + ".cab");
            else MakerFile.Unpack(s, pack, to, ct);
        }
        if (cab is not null) await CatalogFetcher.UnpackAsync(cab, to, ct).ConfigureAwait(false);      // Windows opens cabinets itself
        return Directory.EnumerateFiles(to, "*.inf", SearchOption.AllDirectories).Select(f => new Inf(f, File.ReadAllText(f))).ToList();
    }

    /// <summary>Opens a package and says what of it would be given to Windows for a part of a PC with this Windows. For the tests with real packages.</summary>
    internal async Task<(InfChoice Choice, int Infs)?> LookAsync(MakerPackage p, PcPart part, int build, IJobLog log, CancellationToken ct) =>
        await OpenAsync(p, log, ct).ConfigureAwait(false) is { } infs ? (Choose(infs, part, build), infs.Count) : null;
}
