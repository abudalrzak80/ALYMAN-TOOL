using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Xml;
using Alyman.Core;
using Alyman.Core.Makers;
using Microsoft.Win32;

namespace Alyman.Windows;

/// <summary>
/// What the maker of this PC (Dell, HP, Lenovo, ASUS) has on its own site for this model: the same lists its own update program
/// works with, read without that program. Nothing about this PC is sent, only its model's list is asked for.
/// </summary>
public static class MakerSite
{
    private const long MaxList = 60L << 20;
    private static readonly ConcurrentDictionary<(PcMaker, string, int), (DateTime When, IReadOnlyList<MakerPackage> Packages)> Known = new();
    private static readonly ConcurrentDictionary<(PcMaker, string, int), DateTime> Silent = new();      // so a repair of ten parts does not wait for a dead site ten times
    private static string N(long n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>This PC's model, from what its BIOS says.</summary>
    public static PcModel Model()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            string? V(string name) => k?.GetValue(name) as string;
            return PcModels.Read(V("SystemManufacturer"), V("SystemProductName"), V("SystemSKU"), V("BaseBoardProduct"), V("BaseBoardManufacturer"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return PcModel.Unknown; }
    }

    /// <summary>The model's driver packages; empty when the maker lists none for it, null when the site could not be reached.</summary>
    /// <param name="build">The Windows they are for; null = this one.</param>
    public static async Task<IReadOnlyList<MakerPackage>?> PackagesAsync(PcModel model, IJobLog log, CancellationToken ct, int? build = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(log);
        int windows = build ?? CatalogFetcher.Build;
        if (model.Maker == PcMaker.None) return [];
        var key = (model.Maker, model.Code + "|" + model.Name, windows);
        if (Known.TryGetValue(key, out var had) && DateTime.UtcNow - had.When < TimeSpan.FromHours(6)) return had.Packages;
        if (Silent.TryGetValue(key, out var since) && DateTime.UtcNow - since < TimeSpan.FromMinutes(3)) { log.Write(LogKind.Info, "  موقع " + model.MakerName + " ما ردّ قبل شوي: جرّب بعد كم دقيقة"); return null; }
        string dir = Path.Combine(Path.GetTempPath(), "ALYMAN-lists-" + Guid.NewGuid().ToString("N")[..8]);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMinutes(6));
        try
        {
            Directory.CreateDirectory(dir);
            var found = model.Maker switch
            {
                PcMaker.Dell => await DellAsync(model, dir, cts.Token).ConfigureAwait(false),
                PcMaker.Hp => await HpAsync(model, windows, dir, cts.Token).ConfigureAwait(false),
                PcMaker.Asus => await AsusAsync(model, windows, dir, cts.Token).ConfigureAwait(false),
                _ => await LenovoAsync(model, windows, dir, log, cts.Token).ConfigureAwait(false),
            };
            Known[key] = (DateTime.UtcNow, found);
            return found;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or XmlException or UnauthorizedAccessException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            Silent[key] = DateTime.UtcNow;
            log.Write(LogKind.Info, "  موقع " + model.MakerName + " ما ردّ متل ما لازم: " + e.Message);
            return null;
        }
        finally { CatalogFetcher.TryDelete(dir); }
    }

    /// <summary>One file of a maker's site, asked again after a while when the site is busy: Dell's now and then refuses for a moment.</summary>
    /// <returns>Its SHA-256; null when it is not there.</returns>
    private static async Task<byte[]?> GetAsync(PcMaker maker, Uri url, string file, CancellationToken ct)
    {
        for (int i = 0; ; i++)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromMinutes(3));
                return await VendorSuiteStore.DownloadAsync(url, file, MaxList, u => MakerPackages.IsTrusted(maker, u), cts.Token).ConfigureAwait(false)
                    ?? throw new InvalidDataException(url.Host + ": redirect or size");
            }
            catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) { return null; }
            catch (Exception e) when (i < 2 && !ct.IsCancellationRequested && Passing(e)) { await Task.Delay(TimeSpan.FromSeconds(3 * (i + 1)), ct).ConfigureAwait(false); }
        }
    }

    /// <summary>A trouble that may be over in a moment; a name that cannot be found is no internet.</summary>
    internal static bool Passing(Exception e) => e is IOException or OperationCanceledException
        || e is HttpRequestException h && h.HttpRequestError != HttpRequestError.NameResolutionError && (h.StatusCode is null or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout || (int)h.StatusCode >= 500);

    /// <summary>The list inside a cabinet, opened by Windows itself, which names the only file of a cabinet after the cabinet.</summary>
    internal static async Task<string> XmlOfAsync(string cab, CancellationToken ct)
    {
        string to = cab + ".x";
        await CatalogFetcher.UnpackAsync(cab, to, ct).ConfigureAwait(false);
        var files = Directory.GetFiles(to, "*", SearchOption.AllDirectories);
        return files.FirstOrDefault(f => f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) ?? (files.Length == 1 ? files[0] : throw new InvalidDataException(Path.GetFileName(cab) + ": no list inside, " + N(files.Length) + " files"));
    }

    private static async Task<IReadOnlyList<MakerPackage>> DellAsync(PcModel model, string dir, CancellationToken ct)
    {
        string index = Path.Combine(dir, "index.cab"), cab = Path.Combine(dir, "model.cab");
        if (await GetAsync(PcMaker.Dell, DellCatalog.Index, index, ct).ConfigureAwait(false) is null) return [];
        string names = await XmlOfAsync(index, ct).ConfigureAwait(false);
        var at = await Task.Run(() => { using var s = File.OpenRead(names); return DellCatalog.ListOf(s, model); }, ct).ConfigureAwait(false);
        if (at is not var (url, sum)) return [];
        if (!VendorSuiteStore.Pinned(await GetAsync(PcMaker.Dell, url, cab, ct).ConfigureAwait(false), sum)) throw new InvalidDataException(Path.GetFileName(url.AbsolutePath) + ": SHA-256");
        string list = await XmlOfAsync(cab, ct).ConfigureAwait(false);
        return await Task.Run(() => { using var s = File.OpenRead(list); return DellCatalog.Packages(s); }, ct).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<MakerPackage>> HpAsync(PcModel model, int build, string dir, CancellationToken ct)
    {
        string index = Path.Combine(dir, "index.cab");
        if (await GetAsync(PcMaker.Hp, HpCatalog.Index, index, ct).ConfigureAwait(false) is null) return [];
        string names = await XmlOfAsync(index, ct).ConfigureAwait(false);
        var lists = await Task.Run(() => { using var s = File.OpenRead(names); return HpCatalog.ListsOf(s, model, build); }, ct).ConfigureAwait(false);
        // each list has only the newest package of a kind: the one before it has those for the Windows before it
        var found = new List<MakerPackage>();
        int read = 0;
        foreach (var url in lists)
        {
            string cab = Path.Combine(dir, "list" + N(read) + ".cab");
            if (await GetAsync(PcMaker.Hp, url, cab, ct).ConfigureAwait(false) is null) continue;
            string list = await XmlOfAsync(cab, ct).ConfigureAwait(false);
            found.AddRange(await Task.Run(() => { using var s = File.OpenRead(list); return HpCatalog.Packages(s, HpCatalog.WindowsOf(url)); }, ct).ConfigureAwait(false));
            if (++read == 2) break;
        }
        return MakerPackages.Joined(found);
    }

    private static async Task<IReadOnlyList<MakerPackage>> LenovoAsync(PcModel model, int build, string dir, IJobLog log, CancellationToken ct)
    {
        var entries = new List<(LenovoEntry Entry, int Windows)>();
        foreach (var url in LenovoCatalog.ListsOf(model, build))
        {
            string file = Path.Combine(dir, Path.GetFileName(url.AbsolutePath));
            if (await GetAsync(PcMaker.Lenovo, url, file, ct).ConfigureAwait(false) is null) continue;
            using var s = File.OpenRead(file);
            entries.AddRange(LenovoCatalog.Entries(s).Select(e => (e, LenovoCatalog.WindowsOf(url))));
        }
        var found = new ConcurrentDictionary<int, MakerPackage>();
        int bad = 0;
        var asked = entries.DistinctBy(e => e.Entry.Url).Select((e, i) => (e.Entry, e.Windows, i)).ToList();
        await Parallel.ForEachAsync(asked, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, async (e, token) =>
        {
            string file = Path.Combine(dir, "p" + N(e.i) + ".xml");
            try
            {
                if (!VendorSuiteStore.Pinned(await GetAsync(PcMaker.Lenovo, e.Entry.Url, file, token).ConfigureAwait(false), e.Entry.Sha256)) { Interlocked.Increment(ref bad); return; }
                using var s = File.OpenRead(file);
                if (LenovoCatalog.Package(s, e.Entry, e.Windows) is { } p) found[e.i] = p;
            }
            catch (Exception x) when (x is HttpRequestException or IOException or InvalidDataException or XmlException or OperationCanceledException && !token.IsCancellationRequested)
            { Interlocked.Increment(ref bad); AppLog.Warn("Lenovo, " + e.Entry.Url.AbsolutePath + ": " + x.Message); }
        }).ConfigureAwait(false);
        if (bad > 0 && bad == asked.Count) throw new InvalidDataException(N(bad) + " descriptions failed");
        if (bad > 0) log.Write(LogKind.Info, "  " + N(bad) + " من " + N(asked.Count) + " وصف حزمة ما انقرى من موقع Lenovo");
        return MakerPackages.Joined(found.OrderBy(f => f.Key).Select(f => f.Value));
    }

    private static async Task<IReadOnlyList<MakerPackage>> AsusAsync(PcModel model, int build, string dir, CancellationToken ct)
    {
        int read = 0;
        foreach (string name in AsusCatalog.NamesOf(model))
        {
            var found = new List<MakerPackage>();
            foreach (var url in AsusCatalog.ListsOf(name, build))
            {
                string file = Path.Combine(dir, "list" + N(read++) + ".json");
                if (await GetAsync(PcMaker.Asus, url, file, ct).ConfigureAwait(false) is null) continue;
                if (await Task.Run(() => { using var s = File.OpenRead(file); return AsusCatalog.Packages(s, AsusCatalog.WindowsOf(url)); }, ct).ConfigureAwait(false) is not { } list) break;      // no model of this name
                found.AddRange(list);
            }
            if (found.Count > 0) return MakerPackages.Joined(found);
        }
        return [];
    }
}
