using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Alyman.Core;
using Alyman.Core.Drivers;

namespace Alyman.Windows;

/// <summary>
/// Huawei and Honor drivers from the makers' own sites: their PC suite is downloaded, its signature checked, and only
/// the driver folder is taken out of it (nothing of the suite is installed). Every INF must be WHQL-signed by Microsoft.
/// Kept under Drivers\_Web and in the vault, so it installs offline next time.
/// </summary>
public static class VendorSuiteStore
{
    private static string Sys(string exe) => Path.Combine(Environment.SystemDirectory, exe);
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>The INFs of a folder whose catalogs are all signed by Microsoft (WHQL) and trusted by Windows.</summary>
    internal static List<string> Verified(string folder)
    {
        var list = new List<string>();
        if (!Directory.Exists(folder)) return list;
        foreach (var inf in Directory.EnumerateFiles(folder, "*.inf", SearchOption.TopDirectoryOnly))
        {
            string text;
            try { text = File.ReadAllText(inf); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            var cats = DriverCatalog.InfCatalogs(text).Select(c => Path.Combine(folder, c)).Where(File.Exists).ToList();
            if (cats.Count > 0 && cats.All(CatalogSignature.IsMicrosoftSigned)) list.Add(inf);
        }
        return list;
    }

    /// <summary>The installer is signed by the maker and Windows trusts that signature.</summary>
    private static bool SignedBy(string exe, VendorSuite suite)
    {
        try
        {
#pragma warning disable SYSLIB0057 // reading the Authenticode signer of a file; no certificate is loaded from bytes
            using var cert = X509Certificate.CreateFromSignedFile(exe);
#pragma warning restore SYSLIB0057
            return VendorSuites.IsSigner(suite, cert.Subject) && CatalogSignature.Trusted(exe);
        }
        catch (CryptographicException) { return false; }
    }

    /// <summary>Downloads to a file, at most <paramref name="max"/> bytes; the final address (after redirects) must pass <paramref name="hostOk"/>. A line that goes silent is given up.</summary>
    internal static async Task<byte[]?> DownloadAsync(Uri url, string file, long max, Func<Uri?, bool> hostOk, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(CatalogFetcher.Silence);
        using var r = await CatalogFetcher.Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        if (!hostOk(r.RequestMessage?.RequestUri)) return null;
        r.EnsureSuccessStatusCode();
        if (r.Content.Headers.ContentLength > max) return null;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var src = await r.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
        await using var dst = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        var buf = new byte[81920];
        long total = 0;
        int n;
        while ((n = await src.ReadAsync(buf, cts.Token).ConfigureAwait(false)) > 0)
        {
            cts.CancelAfter(CatalogFetcher.Silence);
            total += n;
            if (total > max) return null;
            sha.AppendData(buf, 0, n);
            await dst.WriteAsync(buf.AsMemory(0, n), cts.Token).ConfigureAwait(false);
        }
        return sha.GetHashAndReset();
    }

    internal static bool Pinned(byte[]? hash, string expected) =>
        hash is not null && CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(expected));

    /// <summary>
    /// 7z.exe, held open while it is used: nobody can change, rename or delete a held file, so what was checked is
    /// exactly what runs (elevated). Files in Program Files need no hold, only administrators can write there.
    /// </summary>
    private sealed class SevenZipExe(string exe, params FileStream[] held) : IDisposable
    {
        public string Exe { get; } = exe;

        public void Dispose()
        {
            foreach (var f in held) f.Dispose();
        }
    }

    /// <summary>Opens a file so it cannot change while held, and checks its SHA-256 through that same handle.</summary>
    private static FileStream? HoldPinned(string file, string sha256)
    {
        try
        {
            var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (Pinned(SHA256.HashData(f), sha256)) return f;
            f.Dispose();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static SevenZipExe? HoldStationCopy(string exe, string dll)
    {
        var e = HoldPinned(exe, SevenZip.ExeSha256);
        var d = HoldPinned(dll, SevenZip.DllSha256);
        if (e is not null && d is not null) return new SevenZipExe(exe, e, d);
        e?.Dispose();
        d?.Dispose();
        return null;
    }

    /// <summary>7z.exe: an installed 7-Zip, the station's copy, or the official release (pinned by SHA-256) fetched once.</summary>
    private static async Task<SevenZipExe?> SevenZipAsync(string stationRoot, IJobLog log, CancellationToken ct)
    {
        foreach (var pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            if (pf.Length == 0) continue;
            string p = Path.Combine(pf, "7-Zip", "7z.exe");
            if (File.Exists(p) && File.Exists(Path.Combine(pf, "7-Zip", "7z.dll"))) return new SevenZipExe(p);
        }
        string dir = Path.Combine(stationRoot, "Tools", "7-Zip");
        string exe = Path.Combine(dir, "7z.exe"), dll = Path.Combine(dir, "7z.dll");
        if (File.Exists(exe) || File.Exists(dll))
        {
            if (HoldStationCopy(exe, dll) is { } ready) return ready;
            // changed since it was fetched (or another version put there by hand): never run it, fetch the official one again
            log.Write(LogKind.Note, "    نسخة 7-Zip بمجلد الأدوات ما بتطابق الأصلية، رح جيب الأصلية من جديد");
            foreach (var f in new[] { exe, dll })
                try { File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        log.Write(LogKind.Progress, "    أداة فك الملفات 7-Zip " + SevenZip.Version + " من موقعها الرسمي (مرة وحدة)…");
        string tmp = Path.Combine(Path.GetTempPath(), "alyman-7z-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        try
        {
            static bool Https(Uri? u) => u is { Scheme: "https" };
            string reader = Path.Combine(tmp, "7zr.exe"), setup = Path.Combine(tmp, "7z-setup.exe");
            if (!Pinned(await DownloadAsync(SevenZip.Reader, reader, SevenZip.ReaderSize, Https, ct).ConfigureAwait(false), SevenZip.ReaderSha256)
                || !Pinned(await DownloadAsync(SevenZip.Setup, setup, SevenZip.SetupSize, Https, ct).ConfigureAwait(false), SevenZip.SetupSha256))
            { log.Write(LogKind.Warn, "    ملف 7-Zip ما بيطابق بصمته الرسمية: انرفض"); return null; }
            // %TEMP% is writable by every program of this user: hold both files and check them again right before the run
            using (var heldReader = HoldPinned(reader, SevenZip.ReaderSha256))
            using (var heldSetup = HoldPinned(setup, SevenZip.SetupSha256))
            {
                if (heldReader is null || heldSetup is null) { log.Write(LogKind.Warn, "    ملف 7-Zip تغيّر بعد التنزيل: انرفض"); return null; }
                Directory.CreateDirectory(dir);
                await ProcessRunner.RunAsync(reader, ["x", setup, "-o" + dir, "-y", "7z.exe", "7z.dll"], TimeSpan.FromMinutes(2), ct).ConfigureAwait(false);
            }
            return HoldStationCopy(exe, dll);
        }
        finally { try { Directory.Delete(tmp, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    public static async Task<WebOutcome> StageAsync(string stationRoot, VendorSuite suite, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(suite);
        ArgumentNullException.ThrowIfNull(log);
        string web = Path.Combine(stationRoot, "Drivers", "_Web");
        string dest = Path.Combine(web, suite.FolderName);
        if (Verified(dest) is { Count: > 0 } kept) return await InstallAsync(stationRoot, suite, dest, kept, log, ct).ConfigureAwait(false);

        log.Write(LogKind.Progress, "  موقع " + suite.Name + " الرسمي: تعاريف الشركة نفسها…");
        string work = Path.Combine(web, suite.Key + "-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromMinutes(20));
            Directory.CreateDirectory(work);
            string file = Path.Combine(work, "download.bin");
            if (await DownloadAsync(suite.Download, file, VendorSuites.MaxBytes, u => VendorSuites.IsTrustedDownload(suite, u), cts.Token).ConfigureAwait(false) is null)
            { log.Write(LogKind.Warn, "    الرابط حوّل لموقع غير موقع الشركة أو الملف كبير زيادة: انرفض"); return WebOutcome.Failed; }

            string installer = file;
            if (suite.Inner is not null)
            {
                using var zip = ZipFile.OpenRead(file);
                var entry = zip.Entries.FirstOrDefault(e => VendorSuites.IsInner(suite, e.FullName));
                if (entry is null || entry.Length > VendorSuites.MaxBytes) { log.Write(LogKind.Info, "    الحزمة ما فيها برنامج التنصيب المتوقع"); return WebOutcome.NotFound; }
                installer = Path.Combine(work, "setup.exe");
                entry.ExtractToFile(installer);
            }
            if (!SignedBy(installer, suite)) { log.Write(LogKind.Warn, "    برنامج التنصيب مش موقّع من " + suite.Signer + ": انرفض"); return WebOutcome.Failed; }

            using var sevenZip = await SevenZipAsync(stationRoot, log, cts.Token).ConfigureAwait(false);
            if (sevenZip is null) return WebOutcome.Failed;
            string outDir = Path.Combine(work, "x");
            await ProcessRunner.RunAsync(sevenZip.Exe, ["x", installer, "-o" + outDir, "-y", suite.DriverDir + @"\*"], TimeSpan.FromMinutes(5), cts.Token).ConfigureAwait(false);
            string drivers = Path.Combine(outDir, suite.DriverDir);
            if (!Directory.Exists(drivers)) { log.Write(LogKind.Info, "    ما لقيت مجلد التعاريف جوّا برنامج الشركة"); return WebOutcome.NotFound; }

            // keep only what is WHQL-signed: an INF without a valid Microsoft catalog is dropped, never installed
            var good = Verified(drivers);
            foreach (var inf in Directory.EnumerateFiles(drivers, "*.inf").Where(i => !good.Contains(i, StringComparer.OrdinalIgnoreCase)).ToList()) File.Delete(inf);
            if (good.Count == 0) { log.Write(LogKind.Warn, "    ما في تعريف موقّع من مايكروسوفت جوّا برنامج الشركة: ما انثبّت شي"); return WebOutcome.Failed; }
            if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
            Directory.Move(drivers, dest);
        }
        catch (HttpRequestException) { return WebOutcome.Offline; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return WebOutcome.Offline; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        { log.Write(LogKind.Warn, "    " + e.Message); return WebOutcome.Failed; }
        finally { try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

        var infs = Verified(dest);
        log.Write(LogKind.Ok, "    " + suite.Name + ": " + N(infs.Count) + " تعريف موقّع من مايكروسوفت (WHQL)، برنامج الشركة موقّع من " + suite.Signer);
        var got = await InstallAsync(stationRoot, suite, dest, infs, log, ct).ConfigureAwait(false);
        if (got == WebOutcome.Fixed) await Task.Run(() => VaultStore.Learn(stationRoot, dest, log, ct), ct).ConfigureAwait(false);
        return got;
    }

    private static async Task<WebOutcome> InstallAsync(string stationRoot, VendorSuite suite, string folder, List<string> infs, IJobLog log, CancellationToken ct)
    {
        int ok = 0;
        foreach (var inf in infs)
        {
            var r = await ProcessRunner.RunAsync(Sys("pnputil.exe"), ["/add-driver", inf, "/install"], TimeSpan.FromMinutes(3), ProcessRunner.Oem, ct).ConfigureAwait(false);
            if (InstallResult.PnpAddOk(r.ExitCode)) ok++;
        }
        if (ok == 0) { log.Write(LogKind.Warn, "    ويندوز رفض تعاريف " + suite.Name); return WebOutcome.Failed; }
        AppLog.Info(suite.Name + ": " + N(ok) + " تعريف من " + folder + " (" + stationRoot + ")");
        return WebOutcome.Fixed;
    }
}
