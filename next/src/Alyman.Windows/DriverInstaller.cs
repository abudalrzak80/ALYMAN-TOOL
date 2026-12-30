using Alyman.Core;
using Alyman.Core.Drivers;
using Alyman.Core.Programs;

namespace Alyman.Windows;

/// <summary>Installs a phone driver family. Needs the app to run as administrator.</summary>
public static class DriverInstaller
{
    public static string? FindWinget()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try { var p = Path.Combine(dir.Trim('"'), "winget.exe"); if (File.Exists(p)) return p; }
            catch (ArgumentException) { }
        }
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string alias = Path.Combine(local, "Microsoft", "WindowsApps", "winget.exe");
        return File.Exists(alias) ? alias : null;
    }

    public static async Task<JobResult> InstallAsync(DriverInstallPlan plan, string stationRoot, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(log);
        log.Write(LogKind.Head, "تثبيت " + plan.Title);
        switch (plan.Method)
        {
            case InstallMethod.Winget:
                // a maker's big program is never left to winget: it downloads for minutes and installs at once, with no moment in
                // between to see whether a flashing tool was opened meanwhile. And a Windows LTSC has no winget
                return (plan.Program.Length > 0 ? null : await WingetAsync(plan, stationRoot, log, ct).ConfigureAwait(false))
                    ?? await WithoutWingetAsync(plan, stationRoot, log, ct).ConfigureAwait(false);
            case InstallMethod.InfFolder: return await InfFolderAsync(plan, stationRoot, log, ct).ConfigureAwait(false);
            default:
                log.Write(LogKind.Note, "هذا التعريف يُثبَّت مع أداة التفليش التي تحتاجه (مثل TR Tools أو Chimera)");
                return JobResult.Done(true);
        }
    }

    /// <summary>Null when winget is not there, did not manage, or has nothing to do although the driver is missing.</summary>
    private static async Task<JobResult?> WingetAsync(DriverInstallPlan plan, string stationRoot, IJobLog log, CancellationToken ct)
    {
        if (FindWinget() is not { } wg) return null;
        await SetupRunner.WhenClosedAsync(() => ShopToolStore.Open(stationRoot), TimeSpan.FromSeconds(3), log, ct).ConfigureAwait(false);
        log.Write(LogKind.Progress, "جاري التنزيل والتثبيت… قد يأخذ عدة دقائق");
        var r = await ProcessRunner.RunAsync(wg,
            ["install", "--id", plan.Target, "-e", "--source", "winget", "--silent", "--no-upgrade", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"],
            TimeSpan.FromMinutes(25), ct).ConfigureAwait(false);
        if (r.TimedOut) { log.Write(LogKind.Bad, "انتهت المهلة قبل أن يكتمل التثبيت"); return JobResult.Done(false); }
        switch (InstallResult.Winget(r.ExitCode, r.Lines))
        {
            case InstallOutcome.Installed: log.Write(LogKind.Ok, "تمّ التثبيت: " + plan.Title); return JobResult.Done(true);
            case InstallOutcome.AlreadyInstalled: log.Write(LogKind.Info, "البرنامج مثبّت من قبل: " + plan.Title); return null;
            default:
                foreach (var l in r.Lines.TakeLast(6)) log.Write(LogKind.Info, l);
                log.Write(LogKind.Info, "winget ما زبط (رمز " + r.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")، بجيبه أنا من موقع الشركة");
                return null;
        }
    }

    private static async Task<JobResult> WithoutWingetAsync(DriverInstallPlan plan, string stationRoot, IJobLog log, CancellationToken ct)
    {
        var programs = await Task.Run(() => ShopPrograms.Bringing(plan.Program, ProgramStore.State), ct).ConfigureAwait(false);
        if (programs.Count > 0) return await ProgramStore.InstallAsync(stationRoot, programs, log, ct).ConfigureAwait(false);
        if (plan.Program.Length > 0) log.Write(LogKind.Note, "برنامج الشركة موجود، والتعريف لحاله هو الناقص: بجيب التعريف نفسه");
        return await ModeDriverStore.PrepareAsync(stationRoot, plan.Key, log, ct).ConfigureAwait(false);
    }

    private static async Task<JobResult> InfFolderAsync(DriverInstallPlan plan, string stationRoot, IJobLog log, CancellationToken ct)
    {
        string dir = Path.Combine(stationRoot, "Drivers", plan.Target);
        Directory.CreateDirectory(dir);
        var infs = Directory.EnumerateFiles(dir, "*.inf", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var links = new List<JobLink> { new("folder", dir, "افتح مجلد التعريف") };
        if (plan.HelpUrl.Length > 0) links.Add(new JobLink("url", plan.HelpUrl, "صفحة تنزيل التعريف"));
        if (infs.Count == 0)
        {
            log.Write(LogKind.Warn, "لا توجد ملفات تعريف في المجلد: " + dir);
            log.Write(LogKind.Note, "نزّل التعريف من صفحة التنزيل، فكّ ضغطه داخل هذا المجلد، ثم اضغط «تثبيت» من جديد");
            return new JobResult(false, false, links);
        }
        string pnputil = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
        int ok = 0, fail = 0; bool restart = false;
        foreach (var inf in infs)
        {
            ct.ThrowIfCancellationRequested();
            log.Write(LogKind.Progress, Path.GetRelativePath(dir, inf));
            var r = await ProcessRunner.RunAsync(pnputil, ["/add-driver", inf, "/install"], TimeSpan.FromMinutes(3), ct).ConfigureAwait(false);
            if (InstallResult.PnpAddOk(r.ExitCode)) { ok++; restart |= InstallResult.PnpNeedsRestart(r.ExitCode); }
            else { fail++; log.Write(LogKind.Warn, "لم يُثبَّت: " + Path.GetFileName(inf)); }
        }
        log.Write(fail == 0 ? LogKind.Ok : LogKind.Warn, $"ثُبّت {ok} · فشل {fail}");
        if (fail > 0) log.Write(LogKind.Note, "إذا كان التعريف غير موقّع: أعد التشغيل المتقدّم واختر «تعطيل فرض توقيع التعاريف» (الخيار 7)");
        if (restart) log.Write(LogKind.Note, "يلزم إعادة تشغيل الكمبيوتر لإكمال التثبيت");
        return new JobResult(ok > 0 && fail == 0, restart, links);
    }
}
