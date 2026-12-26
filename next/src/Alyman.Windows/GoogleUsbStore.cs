using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using Alyman.Core;
using Alyman.Core.Drivers;

namespace Alyman.Windows;

/// <summary>
/// Google's USB driver (ADB / Fastboot / Recovery) from Google's own SDK repository: used when the Microsoft catalog
/// cannot be reached or has nothing. Kept under Drivers\_Web, so the next time it installs offline.
/// </summary>
public static class GoogleUsbStore
{
    private static string Sys(string exe) => Path.Combine(Environment.SystemDirectory, exe);

    /// <summary>The Google driver's INF, only when its catalog is signed by Google and Windows trusts it.</summary>
    private static string? VerifiedInf(string folder)
    {
        if (!Directory.Exists(folder)) return null;
        foreach (var inf in Directory.EnumerateFiles(folder, "android_winusb.inf", SearchOption.AllDirectories))
        {
            var cats = DriverCatalog.InfCatalogs(File.ReadAllText(inf));
            string dir = Path.GetDirectoryName(inf)!;
            if (cats.Count > 0 && cats.All(c =>
                GoogleUsbDriver.IsGoogleSigner(CatalogSignature.SignerSubject(Path.Combine(dir, c))) && CatalogSignature.IsTrusted(Path.Combine(dir, c))))
                return inf;
        }
        return null;
    }

    public static async Task<WebOutcome> StageAsync(string stationRoot, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        string web = Path.Combine(stationRoot, "Drivers", "_Web");
        try
        {
            // a copy from an earlier download: no internet needed
            foreach (var old in Directory.Exists(web) ? Directory.EnumerateDirectories(web, "google-usb-driver-r*") : [])
                if (VerifiedInf(old) is { } kept) return await InstallAsync(kept, log, ct).ConfigureAwait(false);

            log.Write(LogKind.Progress, "  موقع Google الرسمي: تعريف Google USB…");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromMinutes(10));
            string xml = await CatalogFetcher.Http.GetStringAsync(new Uri(GoogleUsbDriver.RepositoryUrl), cts.Token).ConfigureAwait(false);
            if (GoogleUsbDriver.Parse(xml) is not { } a || !GoogleUsbDriver.IsTrustedDownload(a.Url)) { log.Write(LogKind.Info, "    قائمة Google ما فيها التعريف"); return WebOutcome.NotFound; }

            string dest = Path.Combine(web, GoogleUsbDriver.FolderName(a.Revision));
            string zip = Path.Combine(web, "google-" + Guid.NewGuid().ToString("N")[..8] + ".zip");
            Directory.CreateDirectory(web);
            try
            {
                using (var r = await CatalogFetcher.Http.GetAsync(a.Url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                {
                    if (!GoogleUsbDriver.IsTrustedDownload(r.RequestMessage?.RequestUri)) { log.Write(LogKind.Warn, "    الرابط حوّل لموقع غير Google: انرفض"); return WebOutcome.Failed; }
                    r.EnsureSuccessStatusCode();
                    using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);   // the hash Google publishes for this archive
                    await using var src = await r.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
                    await using var dst = new FileStream(zip, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                    var buf = new byte[81920];
                    long total = 0;
                    int n;
                    while ((n = await src.ReadAsync(buf, cts.Token).ConfigureAwait(false)) > 0)
                    {
                        total += n;
                        if (total > a.Size) { log.Write(LogKind.Warn, "    الملف أكبر من المعلن: انرفض"); return WebOutcome.Failed; }
                        sha.AppendData(buf, 0, n);
                        await dst.WriteAsync(buf.AsMemory(0, n), cts.Token).ConfigureAwait(false);
                    }
                    if (total != a.Size || !CryptographicOperations.FixedTimeEquals(sha.GetHashAndReset(), a.Sha1))
                    { log.Write(LogKind.Warn, "    الملف ما بيطابق بصمته عند Google: انرفض"); return WebOutcome.Failed; }
                }
                if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
                await Task.Run(() => ZipFile.ExtractToDirectory(zip, dest), cts.Token).ConfigureAwait(false);
            }
            finally { try { File.Delete(zip); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

            if (VerifiedInf(dest) is not { } inf) { log.Write(LogKind.Warn, "    توقيع Google على الحزمة مش موثوق: ما انثبّتت"); return WebOutcome.Failed; }
            log.Write(LogKind.Ok, "    تعريف Google USB r" + a.Revision.ToString(CultureInfo.InvariantCulture) + ": البصمة والتوقيع سليمين");
            return await InstallAsync(inf, log, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException) { return WebOutcome.Offline; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return WebOutcome.Offline; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        { log.Write(LogKind.Warn, "    " + e.Message); return WebOutcome.Failed; }
    }

    private static async Task<WebOutcome> InstallAsync(string inf, IJobLog log, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(Sys("pnputil.exe"), ["/add-driver", inf, "/install"], TimeSpan.FromMinutes(3), ProcessRunner.Oem, ct).ConfigureAwait(false);
        if (InstallResult.PnpAddOk(r.ExitCode)) return WebOutcome.Fixed;
        log.Write(LogKind.Warn, "    ويندوز رفض تعريف Google (رمز " + r.ExitCode.ToString(CultureInfo.InvariantCulture) + ")");
        return WebOutcome.Failed;
    }
}
