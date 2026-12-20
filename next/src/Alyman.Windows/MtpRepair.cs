using System.Globalization;
using System.Management;
using System.Text;
using Alyman.Core;
using Alyman.Core.Drivers;
using Microsoft.Win32;

namespace Alyman.Windows;

/// <summary>One Plug and Play device, as much as the MTP tools need.</summary>
public sealed record PnpDevice(string InstanceId, string Name, string PnpClass, int ErrorCode, IReadOnlyList<string> Ids);

/// <summary>
/// The MTP root fix (ported from v10 "SAMSUNG / MTP ROOT FIX") and the one-click driver bind.
/// Diagnoses first (devices, Windows' own install errors, filters, third-party MTP packages, startup suspects),
/// backs up the registry, then removes only what is known to break MTP and re-installs the broken entries.
/// </summary>
public static class MtpRepair
{
    private static string Sys(string exe) => Path.Combine(Environment.SystemDirectory, exe);
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
    private const string ClassRoot = @"SYSTEM\CurrentControlSet\Control\Class\";
    private const string ServicesRoot = @"SYSTEM\CurrentControlSet\Services\";

    /// <summary>All Plug and Play devices Windows knows right now (connected ones).</summary>
    public static IReadOnlyList<PnpDevice> Devices()
    {
        var list = new List<PnpDevice>();
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Name, DeviceID, PNPClass, ConfigManagerErrorCode, HardwareID, CompatibleID FROM Win32_PnPEntity");
            using var all = s.Get();
            foreach (ManagementBaseObject o in all)
            {
                using (o)
                {
                    var ids = new List<string>();
                    if (o["HardwareID"] is string[] hw) ids.AddRange(hw);
                    if (o["CompatibleID"] is string[] cid) ids.AddRange(cid);
                    list.Add(new PnpDevice(
                        (o["DeviceID"] as string ?? string.Empty).Trim(),
                        (o["Name"] as string ?? string.Empty).Trim(),
                        (o["PNPClass"] as string ?? string.Empty).Trim(),
                        o["ConfigManagerErrorCode"] is uint u ? (int)u : 0,
                        ids.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList()));
                }
            }
        }
        catch (Exception e) when (e is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { }
        return list;
    }

    private static PnpDevice? Find(string instanceId) =>
        Devices().FirstOrDefault(d => d.InstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase));

    private static bool ServiceExists(string name)
    {
        if (name.IndexOfAny(['\\', '/']) >= 0) return false;
        using var k = Registry.LocalMachine.OpenSubKey(ServicesRoot + name);
        return k is not null;
    }

    private static string[] Filters(RegistryKey k, string name) => k.GetValue(name) switch
    {
        string[] many => many,
        string one => [one],
        _ => [],
    };

    /// <summary>Every registry key whose filters matter: the WPD and USB classes and each phone's USB device key.</summary>
    private static IEnumerable<(string Path, bool Wpd)> FilterKeys()
    {
        yield return (ClassRoot + Mtp.WpdClassGuid, true);
        yield return (ClassRoot + Mtp.UsbClassGuid, false);
        using var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
        if (usb is null) yield break;
        foreach (var vidPid in usb.GetSubKeyNames().Where(Mtp.IsPhoneUsbKey))
        {
            using var dev = usb.OpenSubKey(vidPid);
            if (dev is null) continue;
            foreach (var inst in dev.GetSubKeyNames()) yield return (@"SYSTEM\CurrentControlSet\Enum\USB\" + vidPid + "\\" + inst, false);
        }
    }

    /// <summary>One filter value that is (or was) removed: the registry key under HKLM and a line for the log.</summary>
    public sealed record FilterFix(string Key, string Text);

    /// <summary>
    /// Finds (apply: false) or removes (apply: true) foreign or dangling filters. <c>Failed</c> lists the keys that
    /// needed a change but could not be written (a phone's Enum key is often locked even for an administrator):
    /// those are reported, never passed over in silence.
    /// </summary>
    public static (IReadOnlyList<FilterFix> Done, IReadOnlyList<string> Failed) RepairFilters(bool apply)
    {
        var done = new List<FilterFix>();
        var failed = new List<string>();
        foreach (var (path, wpd) in FilterKeys())
        {
            string where = wpd ? "فئة MTP" : path.Contains(@"\Enum\", StringComparison.Ordinal) ? path[(path.LastIndexOf(@"\USB\", StringComparison.Ordinal) + 5)..] : "فئة USB";
            try
            {
                // plan on a read-only handle; only a key that needs a change is opened for writing
                var changes = new List<(string Value, FilterPlan Plan)>();
                using (var k = Registry.LocalMachine.OpenSubKey(path))
                {
                    if (k is null) continue;
                    foreach (var f in new[] { "UpperFilters", "LowerFilters" })
                    {
                        var plan = Mtp.PlanFilters(Filters(k, f), wpd, ServiceExists);
                        if (plan.Changes) changes.Add((f, plan));
                    }
                }
                if (changes.Count == 0) continue;
                if (apply)
                {
                    using var w = Registry.LocalMachine.OpenSubKey(path, writable: true);
                    if (w is null) { failed.Add(where); continue; }
                    foreach (var (f, plan) in changes)
                    {
                        if (plan.Keep.Count > 0) w.SetValue(f, plan.Keep.ToArray(), RegistryValueKind.MultiString);
                        else w.DeleteValue(f, throwOnMissingValue: false);
                    }
                }
                foreach (var (f, plan) in changes)
                    done.Add(new FilterFix(path, f + " = " + string.Join(", ", plan.Drop) + "  @ " + where + (wpd ? "  (فلتر غريب)" : "  (خدمته غير موجودة)")));
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                if (apply) failed.Add(where);
            }
        }
        return (done, failed);
    }

    /// <summary>Times Windows logged "MTP install failed" (WPDClassInstaller 25088) in the last 24 hours, or -1.</summary>
    private static async Task<int> InstallErrors24hAsync(CancellationToken ct)
    {
        const string q = "*[System[Provider[@Name='Microsoft-Windows-WPDClassInstaller'] and (EventID=25088) and TimeCreated[timediff(@SystemTime) <= 86400000]]]";
        var r = await ProcessRunner.RunAsync(Sys("wevtutil.exe"), ["qe", "System", "/q:" + q, "/c:500", "/f:xml"], TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        if (!r.Ok) return -1;
        string all = string.Join('\n', r.Lines);
        int n = 0, i = 0;
        while ((i = all.IndexOf("<Event ", i, StringComparison.Ordinal)) >= 0) { n++; i++; }
        return n;
    }

    /// <summary>The last few MB of setupapi.dev.log, as lines. Empty when it cannot be read.</summary>
    private static List<string> SetupApiTail()
    {
        string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", "setupapi.dev.log");
        var lines = new List<string>();
        try
        {
            using var f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            f.Seek(Math.Max(0, f.Length - (6L << 20)), SeekOrigin.Begin);
            using var r = new StreamReader(f, Encoding.UTF8);
            if (f.Position > 0) r.ReadLine();                         // skip the cut line
            while (r.ReadLine() is { } l) lines.Add(l);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return lines;
    }

    private static IEnumerable<(string Name, string Command)> StartupEntries()
    {
        var keys = new (RegistryKey Hive, string Path)[]
        {
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"),
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
        };
        foreach (var (hive, path) in keys)
        {
            using var k = hive.OpenSubKey(path);
            if (k is null) continue;
            foreach (var name in k.GetValueNames()) yield return (name, k.GetValue(name)?.ToString() ?? string.Empty);
        }
    }

    /// <summary>The full diagnosis and fix, as a job.</summary>
    public static async Task<JobResult> FixAsync(string stationRoot, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        log.Write(LogKind.Head, "إصلاح MTP الجذري (سامسونج وغيره)");

        log.Write(LogKind.Info, "[1] أجهزة سامسونج و MTP الموصولة");
        var devs = await Task.Run(Devices, ct).ConfigureAwait(false);
        var related = devs.Where(d => Mtp.IsMtpRelated(d.PnpClass, d.InstanceId)).ToList();
        if (related.Count == 0) log.Write(LogKind.Note, "لا يوجد. وصّل الجوال وخلّيه مفتوح القفل لنتيجة أدق");
        foreach (var d in related)
            log.Write(d.ErrorCode == 0 ? LogKind.Info : LogKind.Warn, (d.ErrorCode == 0 ? "سليم: " : "معطوب (رمز " + N(d.ErrorCode) + "): ") + d.Name);

        ct.ThrowIfCancellationRequested();
        log.Write(LogKind.Info, "[2] أخطاء تثبيت MTP سجّلها ويندوز آخر 24 ساعة");
        int errors = await InstallErrors24hAsync(ct).ConfigureAwait(false);
        if (errors > 0) log.Write(LogKind.Warn, "تكرر الخطأ 25088 عدد " + N(errors) + " مرة: ويندوز عم يختار تعريف غلط");
        else if (errors == 0) log.Write(LogKind.Ok, "لا يوجد");
        else log.Write(LogKind.Note, "تعذّرت قراءة سجل الأحداث");

        var tail = await Task.Run(SetupApiTail, ct).ConfigureAwait(false);
        var attempts = Mtp.SetupApiFailures(tail);
        if (attempts.Count > 0)
        {
            log.Write(LogKind.Info, "آخر محاولات التثبيت (من setupapi.dev.log):");
            foreach (var l in attempts.Take(40)) log.Write(LogKind.Progress, l);
        }

        ct.ThrowIfCancellationRequested();
        log.Write(LogKind.Info, "[3] فلاتر الريجستري");
        var (filterIssues, _) = await Task.Run(() => RepairFilters(apply: false), ct).ConfigureAwait(false);
        if (filterIssues.Count == 0) log.Write(LogKind.Ok, "لا يوجد فلاتر غريبة");
        foreach (var f in filterIssues) log.Write(LogKind.Bad, f.Text);

        log.Write(LogKind.Info, "[4] حزم تعاريف غير ويندوز مسجّلة لفئة MTP");
        var store = await ProcessRunner.RunAsync(Sys("pnputil.exe"), ["/enum-drivers"], TimeSpan.FromMinutes(2), ProcessRunner.Oem, ct).ConfigureAwait(false);
        var foreign = Mtp.ForeignWpdPackages(PnpUtil.ParseEnumDrivers(store.Lines));
        if (foreign.Count == 0) log.Write(LogKind.Ok, "لا يوجد: ويندوز يستعمل تعريف MTP الأصلي");
        foreach (var p in foreign) log.Write(LogKind.Warn, p.Published + " ← " + p.Original + " | " + p.Provider + " | " + p.Version);

        log.Write(LogKind.Info, "[5] برامج بدء التشغيل لها علاقة بـ MTP");
        var suspects = StartupEntries().Where(e => Mtp.IsSuspectStartup(e.Name, e.Command)).ToList();
        if (suspects.Count == 0) log.Write(LogKind.Ok, "لا يوجد");
        foreach (var (name, cmd) in suspects) log.Write(LogKind.Warn, name + " = " + cmd);
        if (suspects.Count > 0) log.Write(LogKind.Note, "إذا رجعت المشكلة بعد كل ريستارت، هذا البرنامج هو المشتبه الأول");

        bool samsungDriver = ServiceExists("dg_ssudbus") || ServiceExists("ssudmdm");
        log.Write(LogKind.Info, "[6] تعريف سامسونج الرسمي");
        log.Write(samsungDriver ? LogKind.Ok : LogKind.Warn, samsungDriver ? "مثبّت" : "غير مثبّت. ثبّته من صفحة «تعاريف الجوال»");

        ct.ThrowIfCancellationRequested();
        log.Write(LogKind.Head, "المعالجة");
        string backup = Path.Combine(stationRoot, "Backups", "Registry");
        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        bool backedUp = true;
        try
        {
            Directory.CreateDirectory(backup);
            // every key that may change: the two classes, and each phone's own Enum key that has a filter to remove
            var keys = new List<(string Key, string Tag)> { (ClassRoot + Mtp.WpdClassGuid, "WPD"), (ClassRoot + Mtp.UsbClassGuid, "USB") };
            int n = 0;
            foreach (var key in filterIssues.Select(f => f.Key).Distinct(StringComparer.OrdinalIgnoreCase))
                if (!keys.Exists(k => k.Key.Equals(key, StringComparison.OrdinalIgnoreCase))) keys.Add((key, "Enum" + (++n).ToString(CultureInfo.InvariantCulture)));
            foreach (var (key, tag) in keys)
            {
                var r = await ProcessRunner.RunAsync(Sys("reg.exe"), ["export", @"HKLM\" + key, Path.Combine(backup, "MTP_" + stamp + "_" + tag + ".reg"), "/y"],
                    TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
                backedUp &= r.Ok;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { backedUp = false; }
        if (!backedUp && filterIssues.Count > 0)
        {
            log.Write(LogKind.Bad, "تعذّر أخذ نسخة احتياطية من الريجستري، فلم أغيّر الفلاتر");
        }
        else
        {
            if (backedUp) log.Write(LogKind.Note, "نسخة احتياطية من الريجستري: " + backup);
            var (fixedFilters, locked) = await Task.Run(() => RepairFilters(apply: true), ct).ConfigureAwait(false);
            foreach (var f in fixedFilters) log.Write(LogKind.Ok, "أُزيل: " + f.Text);
            foreach (var w in locked)
                log.Write(LogKind.Bad, "ما قدرت عدّل الفلاتر @ " + w + " (المفتاح مقفول). احذف الجهاز من «إدارة الأجهزة» وأعد وصل الجوال، فويندوز بيعمل المفتاح من جديد");
            if (fixedFilters.Count == 0 && locked.Count == 0) log.Write(LogKind.Ok, "الفلاتر سليمة");
        }

        foreach (var p in foreign.Where(Mtp.SafeToRemove))
        {
            ct.ThrowIfCancellationRequested();
            string keep = Path.Combine(stationRoot, "Backups", "Drivers", "WPD-removed_" + stamp);
            Directory.CreateDirectory(keep);
            await ProcessRunner.RunAsync(Sys("pnputil.exe"), ["/export-driver", p.Published, keep], TimeSpan.FromMinutes(1), ProcessRunner.Oem, ct).ConfigureAwait(false);
            var r = await ProcessRunner.RunAsync(Sys("pnputil.exe"), ["/delete-driver", p.Published], TimeSpan.FromMinutes(1), ProcessRunner.Oem, ct).ConfigureAwait(false);
            if (r.ExitCode == 0) log.Write(LogKind.Ok, "أُزيلت حزمة MTP تبع سامسونج " + p.Published + ". تعاريف المودم و Odin باقية. نسخة منها في " + keep);
            else log.Write(LogKind.Warn, "الحزمة " + p.Published + " مستعملة الآن: افصل الجوال وأعد تشغيل الأداة ثم كرّر");
        }

        ct.ThrowIfCancellationRequested();
        log.Write(LogKind.Progress, "إعادة تعريف مداخل سامسونج و MTP المعطوبة…");
        int removed = 0;
        var parents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in related.Where(d => d.ErrorCode is not (0 or 45)))
        {
            if (DeviceProps.ParentId(d.InstanceId) is { } parent) parents.Add(parent);    // asked before it is removed
            var r = await ProcessRunner.RunAsync(Sys("pnputil.exe"), ["/remove-device", d.InstanceId], TimeSpan.FromSeconds(30), ProcessRunner.Oem, ct).ConfigureAwait(false);
            if (r.ExitCode == 0) removed++;
        }
        // only the phone's own ports are looked at again, never the whole PC (that freezes the mouse for seconds)
        await Task.Run(() =>
        {
            foreach (var parent in parents) DeviceProps.Reenumerate(parent);
            DeviceProps.WaitInstalls(TimeSpan.FromSeconds(30));
        }, ct).ConfigureAwait(false);
        await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
        log.Write(LogKind.Ok, "أُعيد تعريف " + N(removed) + " مدخل");

        int forced = 0;
        var infs = DriverBind.MtpInfs();
        string? inf = infs.Count > 0 ? infs[0] : null;
        var broken = (await Task.Run(Devices, ct).ConfigureAwait(false)).Where(d => Mtp.IsBrokenMtp(d.PnpClass, d.Name, d.InstanceId, d.ErrorCode)).ToList();
        if (inf is not null)
            foreach (var d in broken)
                if (d.Ids.Any(id => DriverBind.ForceMtp(id, inf))) { forced++; log.Write(LogKind.Ok, "ركّبت تعريف MTP على: " + d.Name); }

        var left = (await Task.Run(Devices, ct).ConfigureAwait(false)).Where(d => Mtp.IsBrokenMtp(d.PnpClass, d.Name, d.InstanceId, d.ErrorCode)).ToList();
        if (left.Count == 0) log.Write(LogKind.Ok, "لا يوجد MTP معطوب الآن");
        foreach (var d in left) log.Write(LogKind.Warn, "لسّا معطوب: " + d.Name + ". جرّب زر «ربط تعريف» بصفحة الكمبيوتر");
        log.Write(LogKind.Note, "افصل الجوال ورجّع وصّله، واختار «نقل الملفات» على شاشة الجوال");
        return JobResult.Done(left.Count == 0);
    }

    /// <summary>One-click "Have Disk": binds a trusted driver to one interface, then checks it works.</summary>
    public static async Task<JobResult> BindAsync(string instanceId, BindKind kind, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        var dev = await Task.Run(() => Find(instanceId), ct).ConfigureAwait(false);
        if (dev is null) { log.Write(LogKind.Warn, "الجهاز انفصل. وصّله وارجع اضغط"); return JobResult.Done(false); }
        if (kind == BindKind.None) kind = Mtp.Guess(dev.Ids, dev.Name);
        if (kind == BindKind.None) { log.Write(LogKind.Warn, "ما قدرت أعرف نوع هالواجهة (MTP أو ADB أو COM)"); return JobResult.Done(false); }
        log.Write(LogKind.Head, "ربط تعريف موثوق: " + dev.Name);
        log.Write(LogKind.Note, "تعريف موقّع موجود على الويندوز، بينربط على الواجهة متل «Have Disk» بمدير الأجهزة");

        string? inf = DriverBind.InfFor(kind);
        if (inf is null)
        {
            log.Write(LogKind.Warn, "ما لقيت تعريف " + Mtp.Title(kind) + " على هالويندوز"
                + (kind is BindKind.Adb or BindKind.Fastboot ? ". ثبّت تعريف ADB من صفحة «تعاريف الجوال» أولاً" : string.Empty));
            return JobResult.Done(false);
        }
        log.Write(LogKind.Progress, "ربط " + Mtp.Title(kind) + "…");
        string? why = await Task.Run(() => DriverBind.Bind(dev.InstanceId, inf, Mtp.DescriptionFor(kind)), ct).ConfigureAwait(false);
        if (why is not null) { log.Write(LogKind.Bad, "ويندوز رفض الربط: " + why); return JobResult.Done(false); }

        await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
        var after = await Task.Run(() => Find(instanceId), ct).ConfigureAwait(false);
        if (after is { ErrorCode: 0 }) { log.Write(LogKind.Ok, "✔ انربط: " + Mtp.Title(kind)); return JobResult.Done(true); }
        log.Write(LogKind.Warn, "انربط بس الجهاز لسّا فيه مشكلة" + (after is null ? " (انفصل)" : " (رمز " + N(after.ErrorCode) + ")") + ". افصله ورجّع وصّله");
        return JobResult.Done(false);
    }
}
