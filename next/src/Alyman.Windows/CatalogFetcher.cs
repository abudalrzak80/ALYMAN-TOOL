using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Alyman.Core;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>Offline: the site could not be reached at all (no internet, or it is blocked). A site that answers with an error is Failed.</summary>
public enum WebOutcome { Fixed, Gone, NotFound, Failed, Offline }

/// <summary>
/// One device: Microsoft Update Catalog search, download, verify, install, confirm. Everything kept stays in
/// Drivers\_Web\…, so the next time the Drivers-folder step finds it offline.
/// </summary>
public static class CatalogFetcher
{
    internal static readonly HttpClient Http = MakeClient();
    private static readonly ConcurrentDictionary<string, DateTime> Misses = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>This PC's Windows build.</summary>
    internal static int Build => Environment.OSVersion.Version.Build;

    /// <summary>Packages tried on the device at most, and packages downloaded at most (one that turns out to be for another Windows is not a try).</summary>
    private const int MaxTries = 3, MaxDownloads = 6, MaxLooks = 15;

    private static string N(long n) => n.ToString(CultureInfo.InvariantCulture);
    private static string Sys(string exe) => Path.Combine(Environment.SystemDirectory, exe);

    private static HttpClient MakeClient()
    {
        var c = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 }) { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) ALYMAN");
        return c;
    }

    private static async Task<string> PageAsync(HttpRequestMessage req, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(60));
        using var r = await Http.SendAsync(req, cts.Token).ConfigureAwait(false);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
    }

    /// <summary>One page. The catalog answers with an error page now and then, and connections break: asked again before it is given up.</summary>
    private static async Task<string> GetAsync(Uri url, CancellationToken ct)
    {
        for (int i = 0; ; i++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                return await PageAsync(req, ct).ConfigureAwait(false);
            }
            // a connection that broke is no "no internet"; only a name that cannot be found is
            catch (HttpRequestException e) when (e.HttpRequestError != HttpRequestError.NameResolutionError && i < 2) { await Task.Delay(TimeSpan.FromSeconds(1.5 * (i + 1)), ct).ConfigureAwait(false); }
        }
    }

    /// <summary>Every search of the program goes through here: about three a second, and patient when the library says that is too many.</summary>
    internal static readonly LibraryPace Pace = new(TimeSpan.FromMilliseconds(320), [.. new[] { 5, 10, 20, 40, 60, 60 }.Select(s => TimeSpan.FromSeconds(s))]);

    internal static Task<string> SearchAsync(string query, CancellationToken ct, int page = 0) =>
        Pace.AskAsync(() => GetAsync(DriverCatalog.SearchUrl(query, page), ct), ct);

    /// <summary>Waits until the catalog answers again, at most this long.</summary>
    internal static async Task WaitOnlineAsync(TimeSpan most, CancellationToken ct)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); clock.Elapsed < most;)
        {
            // a question asked just while the network was cut may never get an answer: each one has its own limit
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Head, DriverCatalog.SearchUrl("USB"));
                using var r = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                return;
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested) { await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false); }
        }
    }

    /// <summary>An update's own page: its driver's date and the exact devices it is for.</summary>
    internal static async Task<CatalogDetail?> DetailAsync(string updateId, CancellationToken ct) =>
        DriverCatalog.ParseDetail(await GetAsync(DriverCatalog.DetailUrl(updateId), ct).ConfigureAwait(false));

    /// <summary>One page of a search, from 0.</summary>
    internal static async Task<Alyman.Core.Pc.CatalogPage> SearchPageAsync(string query, int page, CancellationToken ct)
    {
        string html = await SearchAsync(query, ct, page).ConfigureAwait(false);
        var rows = DriverCatalog.ParseSearch(html);
        return new(rows, DriverCatalog.Total(html, rows.Count));
    }

    /// <summary>The rows of a search as the catalog gives them; a full page is searched again with this Windows' own word.</summary>
    internal static async Task<IReadOnlyList<CatalogRow>> AllRowsAsync(string query, CancellationToken ct)
    {
        var rows = DriverCatalog.ParseSearch(await SearchAsync(query, ct).ConfigureAwait(false));
        if (rows.Count >= DriverCatalog.PageRows && WindowsFit.Word(Build) is { Length: > 0 } word)
            rows = [.. DriverCatalog.ParseSearch(await SearchAsync(query + " " + word, ct).ConfigureAwait(false)), .. rows];
        return rows.DistinctBy(r => r.Id).ToList();
    }

    /// <summary>What the catalog has for one hardware ID, best first for this Windows.</summary>
    internal static async Task<IReadOnlyList<CatalogRow>> RowsAsync(string query, long maxBytes, CancellationToken ct) =>
        DriverCatalog.Rank(await AllRowsAsync(query, ct).ConfigureAwait(false), query, Build, maxBytes);

    internal static async Task<IReadOnlyList<CatalogFile>> FilesAsync(string updateId, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(DriverCatalog.Base + "DownloadDialog.aspx"))
        {
            Content = new StringContent(DriverCatalog.DownloadForm(updateId), Encoding.ASCII, "application/x-www-form-urlencoded"),
        };
        return DriverCatalog.ParseDownload(await PageAsync(req, ct).ConfigureAwait(false));
    }

    /// <summary>A download that brings nothing for this long is given up; one that is only slow is not.</summary>
    internal static readonly TimeSpan Silence = TimeSpan.FromSeconds(90);

    /// <summary>Downloads to <paramref name="to"/> and checks the SHA-1 the catalog stated; a redirect off Microsoft's hosts is refused.</summary>
    internal static Task<bool> DownloadAsync(CatalogFile f, string to, long maxBytes, IJobLog log, CancellationToken ct) =>
        DownloadAsync(f.Url, DriverCatalog.IsTrustedDownload, HashAlgorithmName.SHA1, f.Sha1, to, maxBytes, log, ct);      // the catalog states SHA-1; it is checked, not trusted for anything else

    /// <summary>Downloads to <paramref name="to"/>: only from hosts that are allowed, also after a redirect, and only what matches the sum.</summary>
    /// <param name="sum">Null when none was published: then the caller has to check what is in the file.</param>
    internal static async Task<bool> DownloadAsync(Uri url, Func<Uri?, bool> hostOk, HashAlgorithmName algorithm, byte[]? sum, string to, long maxBytes, IJobLog log, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Silence);
        using var r = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        if (!hostOk(r.RequestMessage?.RequestUri)) { log.Write(LogKind.Warn, "    الرابط حوّل لموقع تاني غير الرسمي: انرفض"); return false; }
        r.EnsureSuccessStatusCode();
        long all = r.Content.Headers.ContentLength ?? 0;
        if (all > maxBytes) { log.Write(LogKind.Info, "    الحزمة كبيرة كتير: تجاوزتها"); return false; }
        using var sha = IncrementalHash.CreateHash(algorithm);
        await using (var src = await r.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false))
        await using (var dst = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            var buf = new byte[81920];
            long total = 0, told = 0;
            int n;
            while ((n = await src.ReadAsync(buf, cts.Token).ConfigureAwait(false)) > 0)
            {
                cts.CancelAfter(Silence);
                total += n;
                if (total > maxBytes) { log.Write(LogKind.Info, "    الحزمة كبيرة كتير: تجاوزتها"); return false; }
                sha.AppendData(buf, 0, n);
                await dst.WriteAsync(buf.AsMemory(0, n), cts.Token).ConfigureAwait(false);
                if (all > 50L << 20 && total - told >= all / 5 && total < all)
                {
                    told = total;
                    log.Write(LogKind.Progress, "  نزل " + N(total >> 20) + " من " + N(all >> 20) + " MB (" + N(total * 100 / all) + "%)");
                }
            }
        }
        if (sum is null || CryptographicOperations.FixedTimeEquals(sha.GetHashAndReset(), sum)) return true;
        log.Write(LogKind.Warn, "    الملف المنزّل ما بيطابق بصمته الرسمية: انرفض");
        return false;
    }

    /// <summary>Unpacks a driver package into a new folder.</summary>
    internal static async Task UnpackAsync(string cab, string dir, CancellationToken ct, bool keep = false)
    {
        TryDelete(dir);
        Directory.CreateDirectory(dir);
        await ProcessRunner.RunAsync(Sys("expand.exe"), ["-F:*", cab, dir], TimeSpan.FromMinutes(20), ProcessRunner.Oem, ct).ConfigureAwait(false);
        if (!keep) TryDelete(cab);
    }

    /// <summary>INF files in the unpacked package that name this device and whose own .cat is signed by Microsoft.</summary>
    internal static List<string> SignedInfsFor(string dir, IReadOnlyList<string> keys, IJobLog log)
    {
        var good = new List<string>();
        foreach (var inf in Directory.EnumerateFiles(dir, "*.inf", SearchOption.AllDirectories))
        {
            string text;
            try { text = File.ReadAllText(inf); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            if (!AutoHeal.InfNames(text, keys)) continue;
            var cats = DriverCatalog.InfCatalogs(text);
            string folder = Path.GetDirectoryName(inf)!;
            if (cats.Count == 0 || !cats.All(c => CatalogSignature.IsMicrosoftSigned(Path.Combine(folder, c))))
            { log.Write(LogKind.Warn, "    " + Path.GetFileName(inf) + ": توقيعه مش من مايكروسوفت: انرفض"); continue; }
            if (!WindowsFit.InfFits(text, keys, Build)) { log.Write(LogKind.Info, "    " + Path.GetFileName(inf) + ": معمول لنسخة ويندوز غير نسختك"); continue; }
            good.Add(inf);
        }
        return good;
    }

    internal static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            else if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Puts the newest signed package for one hardware ID into the driver store ahead of time (no device needed).</summary>
    public static Task<WebOutcome> StageAsync(string hardwareId, string driversDir, IJobLog log, CancellationToken ct) =>
        FixAsync([hardwareId], driversDir, null, log, ct);

    /// <param name="check">Reads the device back: its problem code, or null when it is gone. Null when staging: an installed package is the success.</param>
    public static async Task<WebOutcome> FixAsync(IReadOnlyList<string> ids, string driversDir, Func<Task<int?>>? check, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(log);
        var keys = AutoHeal.Keys(ids);
        var queries = DriverCatalog.Queries(ids);
        if (keys.Count == 0 || queries.Count == 0) { log.Write(LogKind.Info, "  ما في معرّف ينبحث فيه"); return WebOutcome.NotFound; }
        string family = queries[0];
        if (Misses.TryGetValue(family, out var when) && DateTime.UtcNow - when < TimeSpan.FromMinutes(10))
        { log.Write(LogKind.Info, "  نفس الجهاز انبحث عنه قبل شوي: ما في تعريف بالمكتبة"); return WebOutcome.NotFound; }

        string root = Path.Combine(driversDir, "_Web", DriverCatalog.FolderTag(keys[0]));
        int found = 0, tried = 0, downloads = 0, looks = 0, others = 0;
        bool Enough() => tried >= MaxTries || downloads >= MaxDownloads;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);        // the same package under two of the device's IDs is tried once
        foreach (var q in queries)
        {
            ct.ThrowIfCancellationRequested();
            log.Write(LogKind.Progress, "البحث بمكتبة تعاريف مايكروسوفت: " + q);
            IReadOnlyList<CatalogRow> rows;
            try { rows = await RowsAsync(q, DriverCatalog.MaxBytes, ct).ConfigureAwait(false); }
            catch (HttpRequestException e) when (e.StatusCode is { } code)
            { log.Write(LogKind.Warn, "  مكتبة مايكروسوفت عم ترد بخطأ من عندها (" + N((int)code) + ")، جرّب بعد شوي"); return WebOutcome.Failed; }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
            { log.Write(LogKind.Warn, "  ما قدرت أوصل لمكتبة مايكروسوفت: " + e.Message); return WebOutcome.Offline; }
            if (rows.Count == 0) { log.Write(LogKind.Info, "  ما في نتائج لـ " + q); continue; }
            found += rows.Count;
            log.Write(LogKind.Ok, "  " + N(rows.Count) + " تعريف بالمكتبة لـ " + q);

            foreach (var r in rows)
            {
                if (Enough()) break;
                if (!seen.Add(r.Id)) continue;
                ct.ThrowIfCancellationRequested();
                // its own page says which devices it is for: one made for other devices is not even downloaded
                CatalogDetail? page = null;
                if (looks++ < MaxLooks)
                {
                    try { page = await DetailAsync(r.Id, ct).ConfigureAwait(false); }
                    catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested) { }      // not known: the package itself will say
                }
                if (DriverCatalog.SaysNotFor(page, ids, exact: check is not null && ids.Count > 1)) { others++; continue; }
                downloads++;
                log.Write(LogKind.Info, "  ↓ " + r.Title + (r.Date is { } d ? "  ·  " + d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : string.Empty)
                    + "  ·  " + N(r.Bytes / 1048576) + " MB");
                IReadOnlyList<CatalogFile> files;
                try { files = await FilesAsync(r.Id, ct).ConfigureAwait(false); }
                catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
                { log.Write(LogKind.Warn, "    تعذّر جلب رابط التنزيل: " + e.Message); continue; }
                if (files.Count == 0) { log.Write(LogKind.Info, "    ما في رابط تنزيل رسمي"); continue; }

                int installed = 0;
                for (int i = 0; i < files.Count; i++)
                {
                    var f = files[i];
                    string dir = Path.Combine(root, r.Id[..8] + (i == 0 ? string.Empty : "_" + N(i)));
                    Directory.CreateDirectory(root);
                    string cab = Path.Combine(root, Path.GetFileName(f.Url.AbsolutePath));
                    log.Write(LogKind.Progress, "تنزيل " + Path.GetFileName(cab) + "…");
                    bool ok;
                    try { ok = await DownloadAsync(f, cab, DriverCatalog.MaxBytes, log, ct).ConfigureAwait(false); }
                    catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException && !ct.IsCancellationRequested)
                    { log.Write(LogKind.Warn, "    فشل التنزيل: " + e.Message); ok = false; }
                    if (!ok) { TryDelete(cab); continue; }

                    await UnpackAsync(cab, dir, ct).ConfigureAwait(false);
                    var infs = await Task.Run(() => SignedInfsFor(dir, keys, log), ct).ConfigureAwait(false);
                    if (infs.Count == 0) { log.Write(LogKind.Info, "    الحزمة ما فيها تعريف موقّع بيسمّي جهازك: تجاوزتها"); TryDelete(dir); continue; }
                    tried++;
                    foreach (var inf in infs)
                    {
                        var x = await ProcessRunner.RunAsync(Sys("pnputil.exe"), ["/add-driver", inf, "/install"], TimeSpan.FromMinutes(3), ProcessRunner.Oem, ct).ConfigureAwait(false);
                        if (InstallResult.PnpAddOk(x.ExitCode)) { installed++; log.Write(LogKind.Ok, "    ✔ موقّع من مايكروسوفت ومثبّت: " + Path.GetFileName(inf)); }
                        else log.Write(LogKind.Warn, "    ويندوز رفض " + Path.GetFileName(inf) + " (رمز " + N(x.ExitCode) + ")");
                    }
                }
                if (installed == 0) continue;
                if (check is null) return WebOutcome.Fixed;
                int? code = await check().ConfigureAwait(false);
                if (code is 0) return WebOutcome.Fixed;
                if (code is null) return WebOutcome.Gone;
                log.Write(LogKind.Note, "    التعريف انثبّت بس الجهاز لسّا فيه مشكلة (رمز " + N(code.Value) + "): بجرّب اللي بعده");
            }
            if (Enough()) break;
        }
        if (others > 0 && downloads == 0) log.Write(LogKind.Info, "  كل يلي بالمكتبة معمول لأجهزة تانية من نفس العيلة، مو لهالجهاز");
        if (found == 0) Misses[family] = DateTime.UtcNow;
        return found == 0 ? WebOutcome.NotFound : WebOutcome.Failed;
    }
}
