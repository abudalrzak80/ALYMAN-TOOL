using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Alyman.Core;
using Alyman.Core.Programs;

namespace Alyman.Windows;

/// <summary>Why a program was not fetched, in the technician's words.</summary>
internal sealed class ProgramException(string message) : Exception(message);

/// <summary>An installer that was checked and is held open, so that it cannot change before it runs.</summary>
/// <param name="File">What to run.</param>
internal sealed record CheckedSetup(string File, string Version, FileStream Held) : IDisposable
{
    public void Dispose() => Held.Dispose();
}

/// <summary>
/// Fetches a program from its maker, by the list Microsoft signs (see <see cref="ProgramList"/>). Nothing that does not
/// match its fingerprint and, where the maker signs, its signature leaves here.
/// </summary>
internal static class ProgramFetcher
{
    private const long MaxList = 60L << 20, MaxDatabase = 200L << 20, MaxSetup = 700L << 20;
    private const int MaxHops = 8;
    private static readonly HttpClient Http = MakeClient();

    private static string N(long n) => n.ToString(CultureInfo.InvariantCulture);

    private static HttpClient MakeClient()
    {
        // redirects are followed here, one by one: where a file really came from decides whether it will do
        var c = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(30) }) { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) ALYMAN");
        return c;
    }

    // ---------- the list ----------

    /// <summary>The programs of our catalogue as Microsoft lists them today. Throws <see cref="ProgramException"/> when the list is not Microsoft's.</summary>
    public static async Task<IReadOnlyDictionary<string, ListedProgram>> ListAsync(string folder, IReadOnlyCollection<string> packages, CancellationToken ct)
    {
        string file = Path.Combine(folder, "list.msix");
        await DownloadAsync(ProgramList.Index, file, MaxList, _ => true, null, ct).ConfigureAwait(false);
        await using var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!ProgramList.IsSigner(await Task.Run(() => CatalogSignature.Signer(file), ct).ConfigureAwait(false), ProgramList.Publisher))
            throw new ProgramException("قائمة البرامج مش موقّعة من مايكروسوفت: انرفضت");
        using var zip = new ZipArchive(held, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.GetEntry(ProgramList.IndexInside) is not { Length: <= MaxDatabase } e) throw new ProgramException("قائمة مايكروسوفت تغيّر شكلها، وبدها تحديث من عندنا");
        byte[] database = new byte[e.Length];
        await using (var s = await e.OpenAsync(ct).ConfigureAwait(false)) await s.ReadExactlyAsync(database, ct).ConfigureAwait(false);
        return await Task.Run(() => ProgramList.Read(database, packages), ct).ConfigureAwait(false) ?? throw new ProgramException("قائمة مايكروسوفت تغيّر شكلها، وبدها تحديث من عندنا");
    }

    private static async Task<byte[]> SmallAsync(Uri url, string sha256, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(60));
        using var r = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        r.EnsureSuccessStatusCode();
        if (r.Content.Headers.ContentLength > 16L << 20) throw new ProgramException("ملف من قائمة مايكروسوفت أكبر من المعقول: انرفض");
        byte[] all = await r.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
        return VendorSuiteStore.Pinned(SHA256.HashData(all), sha256) ? all : throw new ProgramException("ملف من قائمة مايكروسوفت ما بيطابق بصمته: انرفض");
    }

    /// <summary>The installer Microsoft's list names for a part, and its version.</summary>
    public static async Task<(ListedInstaller Installer, string Version)> FindAsync(ListedProgram listed, ProgramPart part, CancellationToken ct)
    {
        byte[] versions = await SmallAsync(ProgramList.VersionsUrl(listed), listed.Hash, ct).ConfigureAwait(false);
        if (ProgramList.Newest(versions, listed.Latest) is not { } newest) throw new ProgramException("قائمة مايكروسوفت تغيّر شكلها، وبدها تحديث من عندنا");
        string description = Encoding.UTF8.GetString(await SmallAsync(ProgramList.DescriptionUrl(newest), newest.Sha256, ct).ConfigureAwait(false));
        var all = ProgramList.Installers(description, part.Package) ?? throw new ProgramException("قائمة مايكروسوفت تغيّر شكلها، وبدها تحديث من عندنا");
        return ProgramList.Choose(all, part) is { } i ? (i, newest.Version) : throw new ProgramException("الشركة غيّرت مكان البرنامج أو طريقة تنصيبه، وما بركّب شي ما بعرفه");
    }

    // ---------- the installer ----------

    /// <summary>
    /// Downloads the installer and checks it: the fingerprint of the list, and the maker's signature. An address that
    /// always gives the newest file may be ahead of the list by a day: then the file must come from the maker's own site
    /// from end to end, and be signed by the maker.
    /// </summary>
    public static async Task<CheckedSetup> SetupAsync(ListedInstaller installer, string version, ProgramPart part, string folder, IJobLog log, CancellationToken ct)
    {
        bool zip = part.Kind.StartsWith("zip/", StringComparison.Ordinal);
        string file = Path.Combine(folder, zip ? "download.zip" : part.Kind is "msi" or "wix" ? "setup.msi" : "setup.exe");
        var (sum, home) = await DownloadAsync(installer.Url, file, MaxSetup, u => ProgramList.Official(u, part.From), log, ct).ConfigureAwait(false);
        var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (!SHA256.HashData(held).AsSpan().SequenceEqual(sum)) throw new ProgramException("الملف تغيّر بعد ما نزل: انرفض");
            bool listed = VendorSuiteStore.Pinned(sum, installer.Sha256);
            if (!listed && !(part.Evergreen && home)) throw new ProgramException("الملف ما بيطابق بصمته الرسمية: انرفض");
            string run = file;
            if (zip)
            {
                held.Position = 0;
                run = Path.Combine(folder, "setup.exe");
                Unpack(held, installer.Inside, run);
                held.Dispose();
                held = new FileStream(run, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            if (part.Signer is { } company)
            {
                if (!ProgramList.IsSigner(await Task.Run(() => CatalogSignature.Signer(run), ct).ConfigureAwait(false), company)) throw new ProgramException("البرنامج مش موقّع من " + company + ": انرفض");
            }
            else if (!listed) throw new ProgramException("الملف ما بيطابق بصمته الرسمية: انرفض");
            log.Write(LogKind.Info, "    " + (listed ? "بصمته مطابقة للقائمة" : "أحدث من القائمة، ونازل من موقع الشركة نفسها") + (part.Signer is null ? " (الشركة ما بتوقّع برامجها)" : "، وموقّع من " + part.Signer));
            return new CheckedSetup(run, listed ? version : string.Empty, held);
        }
        catch { held.Dispose(); throw; }
    }

    /// <summary>Takes one file out of a zip. When the zip is newer than the list its name has another number in it: then the only program there.</summary>
    private static void Unpack(Stream zip, string inside, string to)
    {
        using var a = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        string name = inside.Replace('\\', '/');
        var exes = a.Entries.Where(e => e.FullName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).ToList();
        var e = exes.FirstOrDefault(x => x.FullName.Replace('\\', '/').Equals(name, StringComparison.OrdinalIgnoreCase)) ?? (exes.Count == 1 ? exes[0] : null);
        if (e is not { Length: > 0 and <= MaxSetup }) throw new ProgramException("ما لقيت برنامج التنصيب جوّا الملف المضغوط");
        e.ExtractToFile(to, overwrite: true);
    }

    /// <summary>A file straight from Microsoft, for what its list does not have: only its signature speaks for it.</summary>
    public static async Task<CheckedSetup> FromMicrosoftAsync(Uri url, string folder, IJobLog log, CancellationToken ct)
    {
        string file = Path.Combine(folder, "setup.exe");
        var (_, home) = await DownloadAsync(url, file, MaxSetup, u => ProgramList.Official(u, "microsoft.com/"), log, ct).ConfigureAwait(false);
        var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (home && ProgramList.IsSigner(await Task.Run(() => CatalogSignature.Signer(file), ct).ConfigureAwait(false), ProgramList.Publisher)) return new CheckedSetup(file, string.Empty, held);
        await held.DisposeAsync().ConfigureAwait(false);
        throw new ProgramException("الملف مش موقّع من مايكروسوفت: انرفض");
    }

    /// <summary>Downloads a file. A line that breaks or goes silent is tried once more from the beginning.</summary>
    /// <param name="isHome">Whether an address is the maker's own.</param>
    /// <returns>The file's fingerprint, and whether every address on the way was the maker's own and encrypted.</returns>
    private static async Task<(byte[] Sha256, bool Home)> DownloadAsync(Uri url, string file, long max, Func<Uri, bool> isHome, IJobLog? log, CancellationToken ct)
    {
        for (int round = 1; ; round++)
        {
            try { return await OnceAsync(url, file, max, isHome, log, ct).ConfigureAwait(false); }
            catch (Exception e) when (round == 1 && !ct.IsCancellationRequested && e is HttpRequestException or IOException or OperationCanceledException)
            {
                log?.Write(LogKind.Info, "    انقطع التنزيل، بجرّب مرة تانية…");
                await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task<(byte[] Sha256, bool Home)> OnceAsync(Uri url, string file, long max, Func<Uri, bool> isHome, IJobLog? log, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(CatalogFetcher.Silence);
        bool home = true;
        for (int hop = 0; hop < MaxHops; hop++)
        {
            // some makers hand out to mirrors, one or the other without encryption: the fingerprint decides, "home" says it was not theirs
            home &= isHome(url);
            using var r = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if ((int)r.StatusCode is >= 300 and < 400 && r.Headers.Location is { } next)
            {
                url = new Uri(url, next);
                if (url.Scheme is not ("https" or "http")) throw new ProgramException("الرابط حوّل لمكان غريب: انرفض");
                continue;
            }
            r.EnsureSuccessStatusCode();
            long all = r.Content.Headers.ContentLength ?? 0;
            if (all > max) throw new ProgramException("الملف أكبر من المعقول: انرفض");
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var src = await r.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            await using var dst = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            var buf = new byte[81920];
            long total = 0, told = 0;
            int n;
            while ((n = await src.ReadAsync(buf, cts.Token).ConfigureAwait(false)) > 0)
            {
                cts.CancelAfter(CatalogFetcher.Silence);
                total += n;
                if (total > max) throw new ProgramException("الملف أكبر من المعقول: انرفض");
                sha.AppendData(buf, 0, n);
                await dst.WriteAsync(buf.AsMemory(0, n), cts.Token).ConfigureAwait(false);
                if (all > 30L << 20 && total - told >= all / 5 && total < all)
                {
                    told = total;
                    log?.Write(LogKind.Progress, "    نزل " + N(total >> 20) + " من " + N(all >> 20) + " MB (" + N(total * 100 / all) + "%)");
                }
            }
            if (all > 0 && total != all) throw new IOException("cut off");
            return (sha.GetHashAndReset(), home);
        }
        throw new ProgramException("الرابط بيحوّل من مكان لمكان بلا نهاية: انرفض");
    }
}
