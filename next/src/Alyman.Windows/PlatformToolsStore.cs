using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Alyman.Core;
using Alyman.Core.Drivers;
using Alyman.Core.Phone;

namespace Alyman.Windows;

/// <summary>
/// Keeps Google's platform-tools (adb, fastboot) in Tools\platform-tools at the station: fetched from Google by the
/// program when missing, and brought up to the newest stable version once a week. Nothing to install by hand.
/// </summary>
public static class PlatformToolsStore
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static string Folder(string stationRoot) => Path.Combine(stationRoot, "Tools", "platform-tools");
    private static string CheckedFile(string stationRoot) => Path.Combine(stationRoot, "Tools", "platform-tools.checked");

    /// <summary>adb and fastboot are there.</summary>
    public static bool Ready(string stationRoot) =>
        Directory.Exists(Folder(stationRoot)) && PlatformTools.Complete(Directory.EnumerateFiles(Folder(stationRoot)).Select(Path.GetFileName)!);

    private static Version? Installed(string stationRoot)
    {
        try
        {
            string p = Path.Combine(Folder(stationRoot), "source.properties");
            return File.Exists(p) ? PlatformTools.InstalledVersion(File.ReadAllText(p)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool CheckDue(string stationRoot)
    {
        try { return !File.Exists(CheckedFile(stationRoot)) || DateTime.UtcNow - File.GetLastWriteTimeUtc(CheckedFile(stationRoot)) > PlatformTools.UpdateEvery; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    private static void MarkChecked(string stationRoot)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(CheckedFile(stationRoot))!); File.WriteAllText(CheckedFile(stationRoot), DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Makes sure adb and fastboot are there. <paramref name="force"/> looks for a newer version now, else only once a
    /// week. True when they are ready afterwards. Never throws for network or disk trouble: it reports and returns.
    /// </summary>
    public static async Task<bool> EnsureAsync(string stationRoot, IJobLog log, bool force, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            bool ready = Ready(stationRoot);
            if (ready && !force && !CheckDue(stationRoot)) return true;
            log.Write(LogKind.Progress, ready ? "أدوات ADB و Fastboot: عم شوف إذا في نسخة أحدث عند Google…" : "أدوات ADB و Fastboot مش موجودة: عم نزّلها من موقع Google الرسمي…");

            PlatformTools.Release? release;
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromMinutes(2));
                release = PlatformTools.Parse(await CatalogFetcher.Http.GetStringAsync(new Uri(PlatformTools.RepositoryUrl), cts.Token).ConfigureAwait(false));
            }
            if (release is null || !GoogleUsbDriver.IsTrustedDownload(release.Archive.Url))
            {
                log.Write(LogKind.Warn, "  قائمة Google ما فيها نسخة ثابتة من الأدوات");
                return ready;
            }
            var have = Installed(stationRoot);
            if (ready && have is not null && have >= release.Version)
            {
                MarkChecked(stationRoot);
                log.Write(LogKind.Ok, "  الأدوات محدّثة (" + have.ToString(3) + ")");
                return true;
            }
            if (ready && AdbRunningFrom(Folder(stationRoot)))
            {
                log.Write(LogKind.Note, "  في نسخة أحدث (" + release.Version.ToString(3) + ")، بس adb شغّال هلّق: رح تتحدّث المرة الجاية");
                return true;
            }
            bool ok = await InstallAsync(stationRoot, release, log, ct).ConfigureAwait(false);
            if (ok) MarkChecked(stationRoot);
            return ok || ready;
        }
        catch (HttpRequestException) { log.Write(LogKind.Warn, "  ما في إنترنت لموقع Google هلّق: رح نجرّب لحالنا بعدين"); return Ready(stationRoot); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { log.Write(LogKind.Warn, "  موقع Google ما ردّ بالوقت: رح نجرّب بعدين"); return Ready(stationRoot); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        { log.Write(LogKind.Warn, "  " + e.Message); return Ready(stationRoot); }
        finally { Gate.Release(); }
    }

    private static async Task<bool> InstallAsync(string stationRoot, PlatformTools.Release release, IJobLog log, CancellationToken ct)
    {
        string tools = Path.Combine(stationRoot, "Tools");
        string tag = Guid.NewGuid().ToString("N")[..8];
        string zip = Path.Combine(tools, "_dl-platform-tools-" + tag + ".zip");
        string fresh = Path.Combine(tools, "_new-platform-tools-" + tag);
        Directory.CreateDirectory(tools);
        try
        {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromMinutes(10));
                using var r = await CatalogFetcher.Http.GetAsync(release.Archive.Url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                if (!GoogleUsbDriver.IsTrustedDownload(r.RequestMessage?.RequestUri)) { log.Write(LogKind.Warn, "  الرابط حوّل لموقع غير Google: انرفض"); return false; }
                r.EnsureSuccessStatusCode();
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);   // the hash Google publishes for this archive
                await using var src = await r.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
                await using (var dst = new FileStream(zip, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    var buf = new byte[81920];
                    long total = 0;
                    int n;
                    while ((n = await src.ReadAsync(buf, cts.Token).ConfigureAwait(false)) > 0)
                    {
                        total += n;
                        if (total > release.Archive.Size) { log.Write(LogKind.Warn, "  الملف أكبر من المعلن: انرفض"); return false; }
                        sha.AppendData(buf, 0, n);
                        await dst.WriteAsync(buf.AsMemory(0, n), cts.Token).ConfigureAwait(false);
                    }
                    if (total != release.Archive.Size || !CryptographicOperations.FixedTimeEquals(sha.GetHashAndReset(), release.Archive.Sha1))
                    { log.Write(LogKind.Warn, "  الملف ما بيطابق بصمته عند Google: انرفض"); return false; }
                }
            }
            await Task.Run(() => ZipFile.ExtractToDirectory(zip, fresh), ct).ConfigureAwait(false);
            string inner = Path.Combine(fresh, "platform-tools");
            if (!Directory.Exists(inner) || !PlatformTools.Complete(Directory.EnumerateFiles(inner).Select(Path.GetFileName)!))
            { log.Write(LogKind.Warn, "  الحزمة ناقصها ملفات adb أو fastboot: انرفضت"); return false; }
            foreach (var exe in new[] { "adb.exe", "fastboot.exe" })
                if (SignatureProblem(Path.Combine(inner, exe)) is { } why) { log.Write(LogKind.Warn, "  " + exe + ": " + why + ": انرفضت"); return false; }

            // swap in place: the old folder goes aside first, so a failed move leaves the old tools working
            string dest = Folder(stationRoot), aside = Path.Combine(tools, "_old-platform-tools-" + tag);
            if (Directory.Exists(dest)) Directory.Move(dest, aside);
            try { Directory.Move(inner, dest); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (Directory.Exists(aside) && !Directory.Exists(dest)) Directory.Move(aside, dest);
                throw;
            }
            TryDelete(aside);
            log.Write(LogKind.Ok, "  أدوات ADB و Fastboot " + release.Version.ToString(3) + " من Google: البصمة والتوقيع سليمين، وصارت جاهزة");
            AppLog.Info("platform-tools " + release.Version.ToString(3) + " installed in " + dest);
            return true;
        }
        finally
        {
            try { File.Delete(zip); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            TryDelete(fresh);
        }
    }

    /// <summary>Null when the file is signed by Google and Windows trusts it, or carries no signature (the hash from Google's list vouches for it).</summary>
    private static string? SignatureProblem(string file)
    {
        string subject;
        try
        {
#pragma warning disable SYSLIB0057 // only the signer's subject is read; Windows checks the signature itself just below
            using var cert = X509Certificate.CreateFromSignedFile(file);
#pragma warning restore SYSLIB0057
            subject = cert.Subject;
        }
        catch (CryptographicException) { return null; }
        if (!GoogleUsbDriver.IsGoogleSigner(subject)) return "موقّع من غير Google";
        return CatalogSignature.Trusted(file) ? null : "توقيع Google عليه مش موثوق";
    }

    private static bool AdbRunningFrom(string folder)
    {
        foreach (var p in Process.GetProcessesByName("adb"))
        {
            using (p)
            {
                try { if (p.MainModule?.FileName?.StartsWith(folder, StringComparison.OrdinalIgnoreCase) == true) return true; }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return true; }   // cannot tell: assume it is ours
            }
        }
        return false;
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
