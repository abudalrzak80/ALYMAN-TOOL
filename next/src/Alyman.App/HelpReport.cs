using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Alyman.Core;
using Alyman.Core.Pc;
using Alyman.Core.Reports;
using Alyman.Windows;

using CheckState = Alyman.Core.Pc.CheckState;

namespace Alyman.App;

/// <summary>
/// «ابعت تقرير»: one zip, made on this PC only (nothing is sent anywhere), that the technician can pass on by hand:
/// a fresh self-test, the logs of the last two weeks and the driver notes. Personal details are taken out first
/// (see <see cref="ReportScrub"/>).
/// </summary>
internal static class HelpReport
{
    private const int Days = 14;
    private const long MaxFileBytes = 4 * 1024 * 1024;

    public static string Folder(string stationRoot) => Path.Combine(stationRoot, "reports");

    public static async Task<JobResult> MakeAsync(string stationRoot, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        log.Write(LogKind.Head, "تقرير للمساعدة: فحص ذاتي وسجلات، بدون معلومات شخصية");
        log.Write(LogKind.Progress, "الفحص الذاتي (قراءة بس، ما بيغيّر شي)…");
        var report = await SelfTestRunner.RunAsync(stationRoot, c =>
            log.Write(c.State switch { CheckState.Ok => LogKind.Ok, CheckState.Warn => LogKind.Warn, _ => LogKind.Bad }, "  " + c.Title + ": " + c.Detail), ct).ConfigureAwait(false);
        log.Write(SelfTest.ExitCode(report) == 0 ? LogKind.Ok : LogKind.Bad, SelfTest.Summary(report));

        string machine = Environment.MachineName;
        string dir = Folder(stationRoot);
        Directory.CreateDirectory(dir);
        string zipPath = Path.Combine(dir, "ALYMAN-report-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".zip");
        int files = 0;
        await Task.Run(() =>
        {
            using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
            void Add(string name, string text)
            {
                var e = zip.CreateEntry(name, CompressionLevel.Optimal);
                using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
                w.Write(ReportScrub.Clean(text, machine));
                files++;
            }
            Add("selftest.txt", SelfTest.Text(report));
            Add("selftest.json", JsonSerializer.Serialize(new { report.Version, report.At, updates = AppUpdate.IsReleaseBuild ? "on" : "off", exitCode = SelfTest.ExitCode(report), report.Checks }, SelfTestRunner.Json));
            var since = DateTime.Now.AddDays(-Days);
            foreach (var logDir in new[] { AppLog.Folder, Path.Combine(stationRoot, "logs") }.Where(d => !string.IsNullOrEmpty(d)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(logDir)) continue;
                foreach (var f in Directory.EnumerateFiles(logDir!, "alyman-*.log").Where(f => File.GetLastWriteTime(f) >= since).OrderBy(f => f, StringComparer.Ordinal))
                {
                    ct.ThrowIfCancellationRequested();
                    if (Read(f) is { } text) Add("logs/" + Path.GetFileName(f), text);
                }
            }
            if (Read(Path.Combine(stationRoot, "logs", "Driver-Needed.json")) is { } needs) Add("Driver-Needed.json", needs);
            if (Read(Path.Combine(stationRoot, "Drivers", Alyman.Core.Drivers.DriverGuard.FileName)) is { } guard) Add(Alyman.Core.Drivers.DriverGuard.FileName, guard);
        }, ct).ConfigureAwait(false);

        log.Write(LogKind.Ok, "انعمل التقرير (" + files.ToString(CultureInfo.InvariantCulture) + " ملف): " + Path.GetFileName(zipPath));
        log.Write(LogKind.Note, "ما انبعت لأي مكان. ابعته إنت لمين بدك (واتساب أو فلاشة). اسم المستخدم واسم الكمبيوتر و IMEI والأرقام التسلسلية انشالوا منه");
        return new JobResult(true, false, [new JobLink("folder", dir, "افتح مجلد التقارير")]);
    }

    /// <summary>The file's text, its last 4 MB at most (a log is shared while written); null when it cannot be read.</summary>
    private static string? Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length > MaxFileBytes) fs.Seek(-MaxFileBytes, SeekOrigin.End);
            using var r = new StreamReader(fs, Encoding.UTF8);
            return r.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
