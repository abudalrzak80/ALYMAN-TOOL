using System.Globalization;
using System.Management;
using System.Text;
using Alyman.Core;
using Alyman.Core.Drivers;

namespace Alyman.Windows;

public enum CleanKind { Broken, Old, Ghost }

/// <summary>One thing the technician can choose to remove. <see cref="Target"/> is the published INF or the instance ID.</summary>
public sealed record CleanItem(string Id, CleanKind Kind, string Title, string Detail, string Target);

/// <summary>Finds conflicting, broken and ghost drivers (read-only), then removes only what was chosen.</summary>
public static class DriverCleanStore
{
    private static string Sys(string exe) => Path.Combine(Environment.SystemDirectory, exe);
    private static string WinDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>The published INFs connected devices use right now.</summary>
    private static HashSet<string> LiveInfs()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var s = new ManagementObjectSearcher("SELECT InfName FROM Win32_PnPSignedDriver");
            using var all = s.Get();
            foreach (ManagementBaseObject o in all)
                using (o)
                    if (o["InfName"] is string inf && inf.StartsWith("oem", StringComparison.OrdinalIgnoreCase)) set.Add(inf);
        }
        catch (Exception e) when (e is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { }
        return set;
    }

    /// <summary>True when a copy of the file sits in one of the package's folders in the driver store.</summary>
    private static bool InRepository(string original, string leaf)
    {
        string repo = Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository");
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(repo, Path.GetFileNameWithoutExtension(original) + "_*"))
                if (Directory.EnumerateFiles(dir, leaf, SearchOption.AllDirectories).Any()) return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }   // cannot look: do not accuse
        return false;
    }

    /// <summary>Read-only scan. Nothing is changed.</summary>
    public static async Task<IReadOnlyList<CleanItem>> ScanAsync(CancellationToken ct)
    {
        var enumDrivers = await ProcessRunner.RunAsync(Sys("pnputil.exe"), ["/enum-drivers"], TimeSpan.FromMinutes(2), ProcessRunner.Oem, ct).ConfigureAwait(false);
        if (!enumDrivers.Ok) throw new InvalidOperationException("تعذّرت قراءة مخزن التعاريف (pnputil)");
        var live = await Task.Run(LiveInfs, ct).ConfigureAwait(false);

        var packages = new List<CleanPackage>();
        var broken = new List<CleanItem>();
        foreach (var p in PnpUtil.ParseEnumDrivers(enumDrivers.Lines))
        {
            ct.ThrowIfCancellationRequested();
            string text;
            try { text = await File.ReadAllTextAsync(Path.Combine(WinDir, "INF", p.Published), ct).ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            var inf = DriverCleaner.ParseInf(text);
            if (!DriverCleaner.IsPhoneClass(inf.ClassGuid)) continue;
            var pkg = new CleanPackage(p.Published, p.Original, p.Provider, inf.ClassGuid, inf.Date, inf.Version ?? PnpVersion(p.Version), inf.HardwareIds, live.Contains(p.Published));
            packages.Add(pkg);

            var missing = new List<string>();
            foreach (var bin in inf.ServiceBinaries)
            {
                if (DriverCleaner.ResolveBinary(bin, WinDir) is not { } dest) continue;
                string leaf = Path.GetFileName(dest.Replace('\\', Path.DirectorySeparatorChar));
                if (!File.Exists(dest) && !InRepository(p.Original, leaf) && !missing.Contains(leaf, StringComparer.OrdinalIgnoreCase)) missing.Add(leaf);
            }
            if (missing.Count > 0)
                broken.Add(new CleanItem("b" + N(broken.Count + 1), CleanKind.Broken, "حزمة معطوبة: " + pkg.Label,
                    "ناقصها " + string.Join(", ", missing) + ": بتخرّب كل جهاز بتنركّب عليه. بعد إزالتها بيرجع ويندوز لتعريفه الأصلي" + (pkg.Live ? ". ومركّبة الآن على جهاز" : string.Empty),
                    p.Published));
        }

        var items = new List<CleanItem>(broken);
        int n = 0;
        foreach (var d in DriverCleaner.Plan(packages).Where(d => !broken.Any(b => b.Target.Equals(d.Package.Published, StringComparison.OrdinalIgnoreCase))))
            items.Add(new CleanItem("d" + N(++n), CleanKind.Old, "نسخة قديمة: " + d.Package.Label,
                (d.Package.Date is { } dt ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ". " : string.Empty)
                + "الأحدث بيغطّي كل أجهزتها: " + d.KeptInstead.Label, d.Package.Published));

        var ghosts = await ProcessRunner.RunAsync(Sys("pnputil.exe"), ["/enum-devices", "/disconnected"], TimeSpan.FromMinutes(2), ProcessRunner.Oem, ct).ConfigureAwait(false);
        if (ghosts.Ok)
        {
            n = 0;
            foreach (var g in DriverCleaner.ParseDisconnected(ghosts.Lines).Where(DriverCleaner.IsGhostToClean))
                items.Add(new CleanItem("g" + N(++n), CleanKind.Ghost, "جهاز شبح: " + (DriverCleaner.PhoneClasses.TryGetValue(g.ClassGuid, out var cls) ? cls : "USB"),
                    g.InstanceId, g.InstanceId));
        }
        return items;
    }

    private static Version? PnpVersion(string s) => Version.TryParse(s, out var v) ? v : null;

    internal static bool RestorePoint(string description = "ALYMAN - قبل تنظيف التعاريف")
    {
        try
        {
            using var sr = new ManagementClass(@"\\.\root\default", "SystemRestore", null);
            using var inParams = sr.GetMethodParameters("CreateRestorePoint");
            inParams["Description"] = description;
            inParams["RestorePointType"] = 10;   // DEVICE_DRIVER_INSTALL
            inParams["EventType"] = 100;         // BEGIN_SYSTEM_CHANGE
            using var r = sr.InvokeMethod("CreateRestorePoint", inParams, null);
            return r?["ReturnValue"] is uint code && code == 0;
        }
        catch (Exception e) when (e is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Removes the chosen items: restore point, export, delete (never /force), then checks each result.</summary>
    public static async Task<JobResult> ApplyAsync(string stationRoot, IReadOnlyList<CleanItem> chosen, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        ArgumentNullException.ThrowIfNull(log);
        log.Write(LogKind.Head, "تنظيف التعاريف: " + N(chosen.Count) + " عنصر");
        log.Write(LogKind.Progress, "نقطة استعادة للنظام…");
        bool restore = await Task.Run(() => RestorePoint(), ct).ConfigureAwait(false);
        // Windows quietly skips a second point within 24 hours and still answers "done", so the wording stays modest
        log.Write(restore ? LogKind.Ok : LogKind.Warn, restore
            ? "طلبت نقطة استعادة من ويندوز (إذا في وحدة من أقل من 24 ساعة، بيكتفي فيها)"
            : "ما انعملت نقطة استعادة (ممكن تكون مطفأة). النسخ الاحتياطية للتعاريف بتنعمل بكل الأحوال");

        string backup = Path.Combine(stationRoot, "Backups", "Drivers", "_Removed_" + DateTime.Now.ToString("yyyy-MM-dd_HHmm", CultureInfo.InvariantCulture));
        var readme = new List<string> { "ALYMAN - تعاريف انشالت باختيارك  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), "للإرجاع: كبسة يمين على ملف .inf ← Install، أو pnputil /add-driver <مجلد>\\*.inf /subdirs /install", string.Empty };
        int ok = 0, bad = 0;
        foreach (var it in chosen)
        {
            ct.ThrowIfCancellationRequested();
            if (it.Kind == CleanKind.Ghost)
            {
                if (MtpRepair.Devices().Any(d => d.InstanceId.Equals(it.Target, StringComparison.OrdinalIgnoreCase)))
                { log.Write(LogKind.Warn, "تخطّيته لأنه صار موصول الآن: " + it.Target); continue; }
                var r = await ProcessRunner.RunAsync(Sys("pnputil.exe"), ["/remove-device", it.Target], TimeSpan.FromMinutes(1), ProcessRunner.Oem, ct).ConfigureAwait(false);
                if (r.ExitCode == 0) { ok++; log.Write(LogKind.Ok, "انشال الجهاز الشبح: " + it.Target); }
                else { bad++; log.Write(LogKind.Bad, "ويندوز رفض إزالته: " + it.Target); }
                continue;
            }

            string to = Path.Combine(backup, Path.GetFileNameWithoutExtension(it.Target));
            Directory.CreateDirectory(to);
            await ProcessRunner.RunAsync(Sys("pnputil.exe"), ["/export-driver", it.Target, to], TimeSpan.FromMinutes(2), ProcessRunner.Oem, ct).ConfigureAwait(false);
            if (!Directory.EnumerateFiles(to, "*.inf", SearchOption.AllDirectories).Any())
            { bad++; log.Write(LogKind.Warn, "ما انحذف لأن النسخة الاحتياطية فشلت: " + it.Title); continue; }

            string[] args = it.Kind == CleanKind.Broken ? ["/delete-driver", it.Target, "/uninstall"] : ["/delete-driver", it.Target];
            await ProcessRunner.RunAsync(Sys("pnputil.exe"), args, TimeSpan.FromMinutes(3), ProcessRunner.Oem, ct).ConfigureAwait(false);
            if (File.Exists(Path.Combine(WinDir, "INF", it.Target)))
            { bad++; readme.Add("KEPT     " + it.Target + "  " + it.Title); log.Write(LogKind.Bad, "ويندوز رفض حذفه (مستعمل): " + it.Title); }
            else
            { ok++; readme.Add("REMOVED  " + it.Target + "  " + it.Title); log.Write(LogKind.Ok, "انشال: " + it.Title); }
        }
        if (Directory.Exists(backup))
        {
            await File.WriteAllLinesAsync(Path.Combine(backup, "READ-ME.txt"), readme, new UTF8Encoding(true), ct).ConfigureAwait(false);
            log.Write(LogKind.Note, "نسخة من التعاريف اللي انشالت: " + backup);
        }
        await ProcessRunner.RunAsync(Sys("pnputil.exe"), ["/scan-devices"], TimeSpan.FromMinutes(2), ProcessRunner.Oem, ct).ConfigureAwait(false);
        int problems = await Task.Run(() => PcInfo.Problems().Count, ct).ConfigureAwait(false);
        log.Write(LogKind.Ok, "نجح " + N(ok) + " · ما نجح " + N(bad));
        log.Write(problems == 0 ? LogKind.Ok : LogKind.Warn, problems == 0 ? "مدير الأجهزة نظيف الآن" : "في " + N(problems) + " جهاز فيه مشكلة تعريف: شوف صفحة الكمبيوتر");
        JobLink[] links = Directory.Exists(backup) ? [new JobLink("folder", backup, "افتح مجلد النسخة الاحتياطية")] : [];
        return new JobResult(bad == 0, false, links);
    }
}
