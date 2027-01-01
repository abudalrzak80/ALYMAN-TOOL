using System.Globalization;
using System.Management;
using System.ServiceProcess;
using System.Text;
using Alyman.Core;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>The PC repair tools (ported from v10 "PC - REPAIR"). Each needs administrator.</summary>
public static class PcRepair
{
    private static string Sys(string exe) => Path.Combine(Environment.SystemDirectory, exe);
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    public static Task<JobResult> RunAsync(RepairTool tool, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(log);
        log.Write(LogKind.Head, tool.Title);
        return tool.Key switch
        {
            "fixnow" => FixNowAsync(log, ct),
            "sysrepair" => SystemFilesAsync(log, ct),
            "wureset" => Task.Run(() => WindowsUpdateReset(log, ct), ct),
            "netreset" => NetworkAsync(log, ct),
            "timesync" => TimeAsync(log, ct),
            "spooler" => Task.Run(() => Spooler(log), ct),
            "iconcache" => IconCacheAsync(log, ct),
            _ => Task.FromResult(JobResult.Done(false)),
        };
    }

    // ---------- common phone problems ----------

    private static async Task<JobResult> FixNowAsync(IJobLog log, CancellationToken ct)
    {
        bool ok = true;
        log.Write(LogKind.Info, "[1] إطفاء توفير الطاقة على منافذ USB");
        try
        {
            int off = 0, total = 0;
            using var s = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM MSPower_DeviceEnable");
            using var all = s.Get();
            foreach (ManagementObject o in all)
            {
                using (o)
                {
                    if (!(o["InstanceName"] as string ?? string.Empty).Contains("USB", StringComparison.OrdinalIgnoreCase)) continue;
                    total++;
                    if (o["Enable"] is false) continue;
                    try { o["Enable"] = false; o.Put(); off++; }
                    catch (ManagementException) { }
                }
            }
            log.Write(LogKind.Ok, $"انطفى على {N(off)} منفذ من أصل {N(total)}");
        }
        catch (Exception e) when (e is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            ok = false; log.Write(LogKind.Warn, "تعذّر: " + e.Message);
        }

        ct.ThrowIfCancellationRequested();
        log.Write(LogKind.Info, "[2] خدمات الدونغلات والجوالات");
        foreach (var name in new[] { "SCardSvr", "ScDeviceEnum", "WpdBusEnum" })
        {
            var r = await ProcessRunner.RunAsync(Sys("sc.exe"), ["config", name, "start=", "auto"], TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            if (r.ExitCode == 1060) continue;   // the service does not exist on this Windows
            string state = await Task.Run(() => StartService(name), ct).ConfigureAwait(false);
            log.Write(state == "Running" ? LogKind.Ok : LogKind.Warn, name + ": " + state);
        }

        ct.ThrowIfCancellationRequested();
        log.Write(LogKind.Info, "[3] مسح مداخل الجوالات العالقة (أجهزة غير موصولة فقط)");
        var list = await ProcessRunner.RunAsync(Sys("pnputil.exe"), ["/enum-devices", "/disconnected"], TimeSpan.FromMinutes(2), ct).ConfigureAwait(false);
        if (!list.Ok)
        {
            log.Write(LogKind.Note, "هذه الخطوة تحتاج ويندوز 10 نسخة 2004 أو أحدث");
        }
        else
        {
            int removed = 0;
            foreach (var id in RepairResult.GhostPhones(list.Lines))
            {
                var r = await ProcessRunner.RunAsync(Sys("pnputil.exe"), ["/remove-device", id], TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
                if (r.ExitCode == 0) removed++;
            }
            log.Write(LogKind.Ok, $"انمسح {N(removed)} مدخل عالق");
        }

        var wg = DriverInstaller.FindWinget();
        if (wg is not null)
        {
            ct.ThrowIfCancellationRequested();
            log.Write(LogKind.Info, "[4] قفل تعريف libusb (أدوات TR) كي لا يستبدله أي تحديث");
            var r = await ProcessRunner.RunAsync(wg, ["pin", "add", "--id", "mcuee.libusb-win32", "--blocking", "--source", "winget", "--disable-interactivity", "--accept-source-agreements"],
                TimeSpan.FromMinutes(2), ct).ConfigureAwait(false);
            string txt = string.Join(' ', r.Lines);
            if (r.ExitCode == 0 || txt.Contains("already", StringComparison.OrdinalIgnoreCase) || txt.Contains("exists", StringComparison.OrdinalIgnoreCase))
                log.Write(LogKind.Ok, "libusb مقفول");
            else log.Write(LogKind.Note, "libusb غير مثبّت عبر winget، لا حاجة للقفل");
        }
        log.Write(LogKind.Ok, "تم. افحص صفحة «تعاريف الجوال» للتأكد");
        return JobResult.Done(ok);
    }

    private static bool ExplorerRunning()
    {
        var all = System.Diagnostics.Process.GetProcessesByName("explorer");
        foreach (var p in all) p.Dispose();
        return all.Length > 0;
    }

    private static string StartService(string name)
    {
        try
        {
            using var sc = new ServiceController(name);
            if (sc.Status != ServiceControllerStatus.Running)
            {
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
            }
            sc.Refresh();
            return sc.Status.ToString();
        }
        catch (Exception e) when (e is InvalidOperationException or System.ServiceProcess.TimeoutException or System.ComponentModel.Win32Exception)
        {
            return "لم تعمل";
        }
    }

    private static string StopService(string name)
    {
        try
        {
            using var sc = new ServiceController(name);
            if (sc.Status == ServiceControllerStatus.Stopped) return "Stopped";
            sc.Stop();
            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
            return "Stopped";
        }
        catch (Exception e) when (e is InvalidOperationException or System.ServiceProcess.TimeoutException or System.ComponentModel.Win32Exception)
        {
            return "لم تتوقف";
        }
    }

    // ---------- system files ----------

    private static async Task<JobResult> SystemFilesAsync(IJobLog log, CancellationToken ct)
    {
        bool ok = true, restart = false;
        log.Write(LogKind.Info, "[1/3] DISM: إصلاح صورة ويندوز (يتوقف تلقائياً بعد 30 دقيقة)");
        log.Write(LogKind.Progress, "جاري العمل… لا تغلق البرنامج");
        var d = await ProcessRunner.RunAsync(Sys("dism.exe"), ["/Online", "/Cleanup-Image", "/RestoreHealth"], TimeSpan.FromMinutes(30), ProcessRunner.Oem, ct).ConfigureAwait(false);
        if (d.TimedOut) { ok = false; log.Write(LogKind.Warn, "DISM تجاوز 30 دقيقة. غالباً ويندوز أبديت معطوب: شغّل «تصفير ويندوز أبديت» ثم أعد المحاولة"); }
        else if (RepairResult.DismOk(d.ExitCode)) { log.Write(LogKind.Ok, "DISM انتهى بنجاح"); restart |= d.ExitCode == 3010; }
        else { ok = false; log.Write(LogKind.Warn, "DISM انتهى برمز " + N(d.ExitCode)); }

        ct.ThrowIfCancellationRequested();
        log.Write(LogKind.Info, "[2/3] SFC: فحص ملفات النظام");
        log.Write(LogKind.Progress, "جاري الفحص… قد يأخذ 15 دقيقة");
        var s = await ProcessRunner.RunAsync(Sys("sfc.exe"), ["/scannow"], TimeSpan.FromMinutes(45), Encoding.Unicode, ct).ConfigureAwait(false);
        if (s.TimedOut) { ok = false; log.Write(LogKind.Warn, "SFC ما خلص خلال 45 دقيقة وانوقف. أعد تشغيل الكمبيوتر وجرّب مرة تانية"); }
        else if (!s.Started) { ok = false; log.Write(LogKind.Warn, "SFC ما اشتغل: " + s.StartError); }
        else switch (RepairResult.Sfc(s.Lines))
        {
            case SfcOutcome.Clean: log.Write(LogKind.Ok, "ملفات النظام سليمة"); break;
            case SfcOutcome.Repaired: log.Write(LogKind.Ok, "انصلحت ملفات تالفة"); restart = true; break;
            case SfcOutcome.Unfixable: ok = false; log.Write(LogKind.Warn, "بقيت ملفات لم تنصلح. راجع الملف C:\\Windows\\Logs\\CBS\\CBS.log"); break;
            default:
                // a language whose sentences are not known here: Windows' own last words are shown
                foreach (var l in s.Lines.TakeLast(2)) log.Write(LogKind.Info, l);
                log.Write(LogKind.Note, s.Lines.Count > 0 ? "انتهى SFC. اقرأ السطر الأخير أعلاه" : "انتهى SFC برمز " + N(s.ExitCode) + " وما كتب نتيجة");
                break;
        }

        ct.ThrowIfCancellationRequested();
        string drive = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\');
        log.Write(LogKind.Info, "[3/3] فحص القرص " + drive + " (قراءة فقط، بدون إعادة تشغيل)");
        var c = await ProcessRunner.RunAsync(Sys("chkdsk.exe"), [drive, "/scan"], TimeSpan.FromMinutes(40), ProcessRunner.Oem, ct).ConfigureAwait(false);
        if (!c.TimedOut && RepairResult.ChkdskClean(c.ExitCode)) log.Write(LogKind.Ok, "نظام الملفات سليم");
        else { ok = false; log.Write(LogKind.Warn, "فحص القرص وجد ملاحظات (رمز " + N(c.ExitCode) + "). شغّل chkdsk /f عند إعادة التشغيل"); }
        if (restart) log.Write(LogKind.Note, "أعد تشغيل الكمبيوتر لإكمال الإصلاح");
        return JobResult.Done(ok, restart);
    }

    // ---------- Windows Update ----------

    private static JobResult WindowsUpdateReset(IJobLog log, CancellationToken ct)
    {
        string[] services = ["wuauserv", "bits", "cryptsvc", "msiserver"];
        bool ok = true;
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        try
        {
            foreach (var s in services) log.Write(LogKind.Info, "إيقاف " + s + ": " + StopService(s));
            foreach (var dir in new[] { Path.Combine(win, "SoftwareDistribution"), Path.Combine(win, "System32", "catroot2") })
            {
                ct.ThrowIfCancellationRequested();
                string bak = dir + ".alyman-old";
                try
                {
                    if (Directory.Exists(bak)) Directory.Delete(bak, recursive: true);
                    if (Directory.Exists(dir)) { Directory.Move(dir, bak); log.Write(LogKind.Ok, Path.GetFileName(dir) + ": ويندوز سيبنيه من جديد"); }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    ok = false; log.Write(LogKind.Bad, Path.GetFileName(dir) + ": " + e.Message);
                }
            }
        }
        finally
        {
            // also when it is stopped half way: Windows is never left without these services
            foreach (var s in services) log.Write(LogKind.Info, "تشغيل " + s + ": " + StartService(s));
        }
        log.Write(LogKind.Note, "أعد تشغيل الكمبيوتر ثم: الإعدادات ← Windows Update ← التحقق من وجود تحديثات");
        return JobResult.Done(ok, restart: true);
    }

    // ---------- network ----------

    private static async Task<JobResult> NetworkAsync(IJobLog log, CancellationToken ct)
    {
        bool ok = true;
        foreach (var (exe, args, title) in new (string, string[], string)[]
        {
            ("ipconfig.exe", ["/flushdns"], "مسح كاش DNS"),
            ("netsh.exe", ["winsock", "reset"], "تصفير Winsock"),
            ("netsh.exe", ["int", "ip", "reset"], "تصفير TCP/IP"),
            ("netsh.exe", ["winhttp", "reset", "proxy"], "تصفير البروكسي"),
        })
        {
            var r = await ProcessRunner.RunAsync(Sys(exe), args, TimeSpan.FromMinutes(1), ct).ConfigureAwait(false);
            if (r.ExitCode == 0) log.Write(LogKind.Ok, title);
            else { ok = false; log.Write(LogKind.Warn, title + " (رمز " + N(r.ExitCode) + ")"); }
        }
        log.Write(LogKind.Note, "أعد تشغيل الكمبيوتر ليكتمل الإصلاح");
        return JobResult.Done(ok, restart: true);
    }

    // ---------- time ----------

    private static async Task<JobResult> TimeAsync(IJobLog log, CancellationToken ct)
    {
        log.Write(LogKind.Info, "الوقت الآن: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "   المنطقة: " + TimeZoneInfo.Local.Id);
        await ProcessRunner.RunAsync(Sys("sc.exe"), ["config", "w32time", "start=", "auto"], TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        await Task.Run(() => StartService("w32time"), ct).ConfigureAwait(false);
        await ProcessRunner.RunAsync(Sys("w32tm.exe"), ["/config", "/manualpeerlist:time.windows.com,0x9 pool.ntp.org,0x9", "/syncfromflags:manual", "/update"],
            TimeSpan.FromMinutes(1), ct).ConfigureAwait(false);
        var r = await ProcessRunner.RunAsync(Sys("w32tm.exe"), ["/resync", "/force"], TimeSpan.FromMinutes(1), ct).ConfigureAwait(false);
        if (r.ExitCode == 0)
        {
            log.Write(LogKind.Ok, "تمّت المزامنة. الوقت الآن " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            return JobResult.Done(true);
        }
        log.Write(LogKind.Warn, "فشلت المزامنة. تأكد من الإنترنت (رمز " + N(r.ExitCode) + ")");
        return JobResult.Done(false);
    }

    // ---------- printer ----------

    private static JobResult Spooler(IJobLog log)
    {
        StopService("Spooler");
        string dir = Path.Combine(Environment.SystemDirectory, "spool", "PRINTERS");
        int n = 0;
        if (Directory.Exists(dir))
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                try { File.Delete(f); n++; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        string state = StartService("Spooler");
        log.Write(LogKind.Ok, $"انمسح {N(n)} ملف عالق");
        log.Write(state == "Running" ? LogKind.Ok : LogKind.Warn, "خدمة الطباعة: " + state);
        return JobResult.Done(state == "Running");
    }

    // ---------- icon cache ----------

    private static async Task<JobResult> IconCacheAsync(IJobLog log, CancellationToken ct)
    {
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("explorer"))
        {
            using (p) { try { p.Kill(); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } }
        }
        await Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false);
        int n = 0;
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var files = new List<string>();
        string exp = Path.Combine(local, "Microsoft", "Windows", "Explorer");
        if (Directory.Exists(exp)) files.AddRange(Directory.EnumerateFiles(exp, "*cache_*.db"));
        files.Add(Path.Combine(local, "IconCache.db"));
        foreach (var f in files)
        {
            try { if (File.Exists(f)) { File.Delete(f); n++; } } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        // Windows restarts its shell by itself (AutoRestartShell), as the user and not as administrator.
        // Start it here only if it did not come back, so the desktop is never left empty.
        for (int i = 0; i < 10 && !ExplorerRunning(); i++) await Task.Delay(500, CancellationToken.None).ConfigureAwait(false);
        if (!ExplorerRunning())
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = true })?.Dispose();
        log.Write(LogKind.Ok, $"انمسح {N(n)} ملف كاش. الأيقونات ستُبنى من جديد");
        ct.ThrowIfCancellationRequested();
        return JobResult.Done(true);
    }
}
