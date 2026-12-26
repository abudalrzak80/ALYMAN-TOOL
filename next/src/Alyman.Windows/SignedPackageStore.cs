using System.Globalization;
using System.IO.Compression;
using Alyman.Core;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>
/// The chip makers' Microsoft-signed drivers that no Microsoft library has (see <see cref="SignedPackages"/>): the pinned
/// file is downloaded once, only the driver files are taken out of it, every one is checked, and only the drivers that
/// name this device are given to Windows. Kept under Drivers\_Web and in the vault, so next time it needs no internet.
/// </summary>
public static class SignedPackageStore
{
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
    private static string WebRoot(string stationRoot) => Path.Combine(stationRoot, "Drivers", "_Web");

    /// <summary>The package's checked INFs already on this PC, from any of its sources.</summary>
    private static List<string> Kept(string stationRoot, SignedPackage package) =>
        package.Sources.Select(s => VendorSuiteStore.Verified(Path.Combine(WebRoot(stationRoot), package.FolderFor(s)))).FirstOrDefault(v => v.Count > 0) ?? [];

    /// <summary>Those of the INFs that name one of the keys and fit this Windows.</summary>
    private static List<string> Naming(IEnumerable<string> infs, IReadOnlyList<string> keys)
    {
        var list = new List<string>();
        foreach (var inf in infs)
        {
            try
            {
                string text = File.ReadAllText(inf);
                if (AutoHeal.InfNames(text, keys) && WindowsFit.InfFits(text, keys, CatalogFetcher.Build)) list.Add(inf);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return list;
    }

    /// <summary>
    /// Gives Windows the package's driver for these IDs. Fixed: accepted. NotFound: the package has nothing for this device.
    /// Offline: no source answered. Failed: the file was refused, by the checks or by Windows.
    /// </summary>
    public static async Task<WebOutcome> StageAsync(string stationRoot, SignedPackage package, IEnumerable<string> ids, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(log);
        var keys = AutoHeal.Keys(ids);
        try
        {
            var infs = await Task.Run(() => Kept(stationRoot, package), ct).ConfigureAwait(false);
            if (infs.Count == 0)
            {
                var (got, folder) = await DownloadAsync(stationRoot, package, log, ct).ConfigureAwait(false);
                if (folder is null) return got;
                infs = await Task.Run(() => VendorSuiteStore.Verified(folder), ct).ConfigureAwait(false);
                log.Write(LogKind.Ok, "    " + package.Name + ": البصمة مطابقة، و" + N(infs.Count) + " تعريف موقّع من مايكروسوفت (WHQL)");
                await Task.Run(() => VaultStore.Learn(stationRoot, folder, log, ct), ct).ConfigureAwait(false);
            }
            var mine = Naming(infs, keys);
            if (mine.Count == 0) { log.Write(LogKind.Info, "    تعريف " + package.Name + " ما بيذكر هالجهاز"); return WebOutcome.NotFound; }
            int ok = 0;
            foreach (var inf in mine)
            {
                var r = await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), ["/add-driver", inf, "/install"],
                    TimeSpan.FromMinutes(3), ProcessRunner.Oem, ct).ConfigureAwait(false);
                if (InstallResult.PnpAddOk(r.ExitCode)) ok++;
                else log.Write(LogKind.Warn, "    ويندوز رفض: " + Path.GetFileName(inf) + " (رمز " + N(r.ExitCode) + ")");
            }
            return ok > 0 ? WebOutcome.Fixed : WebOutcome.Failed;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { log.Write(LogKind.Warn, "    " + e.Message); return WebOutcome.Failed; }
    }

    /// <summary>The first source that gives the exact file; its driver files end up checked in the package's own folder.</summary>
    internal static async Task<(WebOutcome Outcome, string? Folder)> DownloadAsync(string stationRoot, SignedPackage package, IJobLog log, CancellationToken ct)
    {
        string web = WebRoot(stationRoot);
        var worst = WebOutcome.Offline;
        foreach (var source in package.Sources)
        {
            ct.ThrowIfCancellationRequested();
            log.Write(LogKind.Progress, "  تعريف " + package.Name + " الموقّع من مايكروسوفت (" + N((int)Math.Ceiling(source.Size / 1048576.0)) + " ميغا، مرة وحدة)…");
            string work = Path.Combine(web, package.Key + "-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromMinutes(10));
                Directory.CreateDirectory(work);
                string zipFile = Path.Combine(work, "download.zip");
                var hash = await VendorSuiteStore.DownloadAsync(source.Url, zipFile, source.Size, u => u is { Scheme: "https" }, cts.Token).ConfigureAwait(false);
                if (!VendorSuiteStore.Pinned(hash, source.Sha256))
                {
                    // a site that stopped giving the file away sends a page in its place
                    if (!IsZip(zipFile)) { log.Write(LogKind.Info, "    " + source.Url.Host + Refuses); worst = WebOutcome.Failed; continue; }
                    log.Write(LogKind.Warn, "    الملف مش نفس الملف المفحوص (البصمة مختلفة): انرفض وانمسح");
                    worst = WebOutcome.Failed;
                    continue;
                }
                string outDir = Path.Combine(work, "x");
                await Task.Run(() => Extract(zipFile, outDir, package, source), cts.Token).ConfigureAwait(false);
                // an INF without Microsoft's signature is dropped here, never given to Windows
                var good = await Task.Run(() => VendorSuiteStore.Verified(outDir), cts.Token).ConfigureAwait(false);
                if (good.Count == 0) { log.Write(LogKind.Warn, "    ما في تعريف موقّع من مايكروسوفت جوّا الملف: ما انثبّت شي"); worst = WebOutcome.Failed; continue; }
                foreach (var inf in Directory.EnumerateFiles(outDir, "*.inf").Where(i => !good.Contains(i, StringComparer.OrdinalIgnoreCase)).ToList()) File.Delete(inf);
                string dest = Path.Combine(web, package.FolderFor(source));
                if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
                Directory.Move(outDir, dest);
                return (WebOutcome.Fixed, dest);
            }
            catch (HttpRequestException e)
            {
                // the site answered but no longer has the file: that is not "no internet"
                if (e.StatusCode is not null) worst = WebOutcome.Failed;
                log.Write(LogKind.Info, "    " + source.Url.Host + " ما ردّ");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { log.Write(LogKind.Info, "    " + source.Url.Host + " بطيء كتير"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            { log.Write(LogKind.Warn, "    " + e.Message); worst = WebOutcome.Failed; }
            finally { try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        }
        return (worst, null);
    }

    internal const string Refuses = " ما عاد يعطي الملف (ردّ بصفحة)";

    private static bool IsZip(string file)
    {
        using var f = File.OpenRead(file);
        return f.ReadByte() == 'P' && f.ReadByte() == 'K';
    }

    private static void Extract(string zipFile, string outDir, SignedPackage package, PackageSource source)
    {
        Directory.CreateDirectory(outDir);
        using var zip = ZipFile.OpenRead(zipFile);
        foreach (var e in zip.Entries)
        {
            if (SignedPackages.Target(package, source, e.FullName) is not { } rel) continue;
            string to = Path.Combine(outDir, rel.Replace('\\', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            e.ExtractToFile(to);
        }
    }
}
