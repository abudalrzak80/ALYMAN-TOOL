using System.Globalization;
using Alyman.Core;
using Alyman.Core.Drivers;

namespace Alyman.Windows;

public sealed record DriverBackupInfo(string Name, DateTime Created, int InfCount, long Bytes);

/// <summary>Backs up every third-party driver of this PC (pnputil /export-driver) and puts them back (before or after a format).</summary>
public static class DriverBackupStore
{
    public static string Root(string stationRoot) => Path.Combine(stationRoot, "DriverBackup");

    public static IReadOnlyList<DriverBackupInfo> List(string stationRoot)
    {
        string root = Root(stationRoot);
        if (!Directory.Exists(root)) return Array.Empty<DriverBackupInfo>();
        var list = new List<DriverBackupInfo>();
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            string name = Path.GetFileName(dir);
            if (!DriverBackup.IsValidName(name)) continue;
            var files = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).ToList();
            list.Add(new DriverBackupInfo(name, Directory.GetCreationTime(dir),
                files.Count(f => f.Extension.Equals(".inf", StringComparison.OrdinalIgnoreCase)), files.Sum(f => f.Length)));
        }
        return list.OrderByDescending(b => b.Created).ToList();
    }

    public static async Task<JobResult> BackupAsync(string stationRoot, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        string name = DriverBackup.NewName(Environment.MachineName, DateTime.Now);
        string dir = Path.Combine(Root(stationRoot), name);
        log.Write(LogKind.Head, "نسخ احتياطي لكل تعاريف هذا الكمبيوتر");
        var (infs, code) = await ExportAsync(dir, log, ct).ConfigureAwait(false);
        if (infs == 0) return JobResult.Done(false);
        log.Write(LogKind.Note, "انسخ مجلد DriverBackup إلى فلاشة قبل الفورمات");
        return new JobResult(code == 0, false, [new("folder", dir, "افتح مجلد النسخة")]);
    }

    /// <summary>Exports every third-party driver into <paramref name="dir"/>; an export that saved nothing is removed again.</summary>
    internal static async Task<(int Infs, int Code)> ExportAsync(string dir, IJobLog log, CancellationToken ct)
    {
        Directory.CreateDirectory(dir);
        log.Write(LogKind.Progress, "جاري التصدير إلى " + dir);
        var r = await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), ["/export-driver", "*", dir],
            TimeSpan.FromMinutes(20), ProcessRunner.Oem, ct).ConfigureAwait(false);
        int infs = Directory.EnumerateFiles(dir, "*.inf", SearchOption.AllDirectories).Count();
        if (infs == 0)
        {
            log.Write(LogKind.Bad, "لم يُصدَّر أي تعريف (رمز " + r.ExitCode.ToString(CultureInfo.InvariantCulture) + ")");
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return (0, r.ExitCode);
        }
        log.Write(r.ExitCode == 0 ? LogKind.Ok : LogKind.Warn, $"تمّ حفظ {infs.ToString(CultureInfo.InvariantCulture)} تعريف في: {Path.GetFileName(dir)}");
        return (infs, r.ExitCode);
    }

    public static async Task<JobResult> RestoreAsync(string stationRoot, string name, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (!DriverBackup.IsValidName(name)) { log.Write(LogKind.Bad, "اسم النسخة غير صالح"); return JobResult.Done(false); }
        string dir = Path.Combine(Root(stationRoot), name);
        if (!Directory.Exists(dir)) { log.Write(LogKind.Bad, "النسخة غير موجودة"); return JobResult.Done(false); }
        log.Write(LogKind.Head, "استرجاع التعاريف من النسخة " + name);
        string pnputil = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
        var infs = Directory.EnumerateFiles(dir, "*.inf", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase).ToList();
        int ok = 0, fail = 0; bool restart = false;
        foreach (var inf in infs)
        {
            ct.ThrowIfCancellationRequested();
            log.Write(LogKind.Progress, Path.GetRelativePath(dir, inf));
            var r = await ProcessRunner.RunAsync(pnputil, ["/add-driver", inf, "/install"], TimeSpan.FromMinutes(3), ProcessRunner.Oem, ct).ConfigureAwait(false);
            if (InstallResult.PnpAddOk(r.ExitCode)) { ok++; restart |= InstallResult.PnpNeedsRestart(r.ExitCode); }
            else fail++;
        }
        log.Write(fail == 0 ? LogKind.Ok : LogKind.Warn, $"ثُبّت {ok.ToString(CultureInfo.InvariantCulture)} · فشل {fail.ToString(CultureInfo.InvariantCulture)}");
        if (fail > 0) log.Write(LogKind.Note, "بعض التعاريف لا تناسب هذا الكمبيوتر أو هذه النسخة من ويندوز، وهذا طبيعي");
        if (restart) log.Write(LogKind.Note, "أعد تشغيل الكمبيوتر لإكمال التثبيت");
        return JobResult.Done(ok > 0, restart);
    }
}
