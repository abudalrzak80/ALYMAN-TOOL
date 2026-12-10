using System.Globalization;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using Alyman.Core;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>
/// The whole PC's drivers: asks Windows Update for every driver it has for this PC, compares each with the installed
/// one, and installs only what the technician ticks, after a restore point and a backup of the drivers being replaced.
/// </summary>
public static partial class PcDriverUpdates
{
    private sealed record Device(string InstanceId, string Name, IReadOnlyList<string> Ids, string Version, DateTime? Date, string Inf);

    private static IReadOnlyList<PcDriverUpdate> _last = [];

    /// <summary>The result of the last scan; the page picks from these by Id.</summary>
    public static IReadOnlyList<PcDriverUpdate> Last => Volatile.Read(ref _last);

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
    private static string Sys(string exe) => Path.Combine(Environment.SystemDirectory, exe);

    [GeneratedRegex(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$", RegexOptions.CultureInvariant)]
    private static partial Regex Guid();

    private static List<Device> ReadDevices()
    {
        var drivers = new Dictionary<string, (string Version, DateTime? Date, string Inf)>(StringComparer.OrdinalIgnoreCase);
        var list = new List<Device>();
        try
        {
            using (var s = new ManagementObjectSearcher("SELECT DeviceID, DriverVersion, DriverDate, InfName FROM Win32_PnPSignedDriver"))
            using (var all = s.Get())
            {
                foreach (ManagementBaseObject o in all)
                {
                    using (o)
                    {
                        if (o["DeviceID"] is string id)
                            drivers[id] = ((o["DriverVersion"] as string ?? string.Empty).Trim(), PcDrivers.WmiDate(o["DriverDate"] as string), (o["InfName"] as string ?? string.Empty).Trim());
                    }
                }
            }
            using var e = new ManagementObjectSearcher("SELECT DeviceID, Name, HardwareID, CompatibleID FROM Win32_PnPEntity");
            using var ents = e.Get();
            foreach (ManagementBaseObject o in ents)
            {
                using (o)
                {
                    if (o["DeviceID"] is not string id) continue;
                    var ids = new List<string>();
                    if (o["HardwareID"] is string[] hw) ids.AddRange(hw);
                    if (o["CompatibleID"] is string[] c) ids.AddRange(c);
                    var d = drivers.TryGetValue(id, out var x) ? x : (string.Empty, null, string.Empty);
                    list.Add(new Device(id, (o["Name"] as string ?? string.Empty).Trim(), ids, d.Item1, d.Item2, d.Item3));
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { }
        return list;
    }

    private static List<PcDriverUpdate> Search(List<Device> devices, IJobLog log)
    {
        var sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session") ?? throw new IOException("Windows Update Agent غير موجود");
        dynamic session = Activator.CreateInstance(sessionType)!;
        dynamic found = session.CreateUpdateSearcher().Search("IsInstalled=0 and Type='Driver'");
        int count = (int)found.Updates.Count;
        var list = new List<PcDriverUpdate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < count; i++)
        {
            dynamic u = found.Updates[i];
            string updateId = Convert.ToString(u.Identity.UpdateID, CultureInfo.InvariantCulture) ?? string.Empty;
            if (!seen.Add(updateId)) continue;
            string hw = Convert.ToString(u.DriverHardwareID, CultureInfo.InvariantCulture) ?? string.Empty;
            string title = Convert.ToString(u.Title, CultureInfo.InvariantCulture) ?? string.Empty;
            object? when = u.DriverVerDate;
            long bytes = 0;
            try { bytes = Convert.ToInt64(u.MaxDownloadSize, CultureInfo.InvariantCulture); } catch (Exception e) when (e is InvalidCastException or FormatException or OverflowException) { }
            var dev = devices.FirstOrDefault(d => AutoHeal.WuMatches(hw, d.Ids));
            list.Add(new PcDriverUpdate("u" + N(list.Count + 1), updateId, title,
                Convert.ToString(u.DriverClass, CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(u.DriverManufacturer, CultureInfo.InvariantCulture) ?? string.Empty,
                hw, when is DateTime t ? t : (DateTime?)null, PcDrivers.VersionFromTitle(title), bytes,
                dev?.Name ?? string.Empty, dev?.Version ?? string.Empty, dev?.Date, dev?.Inf ?? string.Empty));
        }
        log.Write(LogKind.Info, "ويندوز أبديت عنده " + N(list.Count) + " تعريف لهالكمبيوتر");
        return list.OrderBy(u => u.Advice).ThenBy(u => u.ClassName, StringComparer.Ordinal).ToList();
    }

    public static async Task<JobResult> ScanAsync(IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        log.Write(LogKind.Head, "فحص تعاريف الكمبيوتر كاملة");
        log.Write(LogKind.Progress, "قراءة الأجهزة والتعاريف المثبّتة…");
        var devices = await Task.Run(ReadDevices, ct).ConfigureAwait(false);
        log.Write(LogKind.Info, N(devices.Count) + " جهاز بالكمبيوتر");
        log.Write(LogKind.Progress, "سؤال ويندوز أبديت عن كل تعاريف هالكمبيوتر (ممكن ياخد دقيقة أو دقيقتين)…");
        // the agent cannot be interrupted once it searches; a stop leaves it to finish quietly in the background
        var found = await Task.Run(() => WindowsUpdateDrivers.WithDriverSearch(() => Search(devices, log), null, log), CancellationToken.None)
            .WaitAsync(ct).ConfigureAwait(false);
        if (found is null) { log.Write(LogKind.Bad, "ما قدرت أسأل ويندوز أبديت: تأكد من الإنترنت ومن خدمة Windows Update"); return JobResult.Done(false); }
        Volatile.Write(ref _last, found);

        foreach (var u in found)
        {
            var kind = u.Advice switch { UpdateAdvice.Recommended => LogKind.Ok, UpdateAdvice.Risky => LogKind.Warn, _ => LogKind.Info };
            log.Write(kind, (u.Device.Length > 0 ? u.Device : u.Title) + "  ·  " + u.ClassName + "  ·  " + u.Why);
        }
        int rec = found.Count(u => u.Advice == UpdateAdvice.Recommended);
        log.Write(found.Count == 0 ? LogKind.Ok : LogKind.Note, found.Count == 0
            ? "كل تعاريف الكمبيوتر محدّثة حسب ويندوز أبديت"
            : "مستحسن " + N(rec) + " · اختياري " + N(found.Count(u => u.Advice == UpdateAdvice.Optional)) + " · بحذر " + N(found.Count(u => u.Advice == UpdateAdvice.Risky)) + ". اختار من القائمة واكبس «ثبّت المحدد»");
        var links = PcDrivers.VendorLinks(PcInfo.Read()).Select(l => new JobLink("url", l.Url, l.Label)).ToList();
        return new JobResult(true, false, links);
    }

    /// <summary>Restore point, backup of each driver being replaced, then download and install through Windows Update.</summary>
    public static async Task<JobResult> InstallAsync(string stationRoot, IReadOnlyList<PcDriverUpdate> chosen, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        ArgumentNullException.ThrowIfNull(log);
        log.Write(LogKind.Head, "تحديث تعاريف الكمبيوتر: " + N(chosen.Count));
        log.Write(LogKind.Progress, "نقطة استعادة للنظام…");
        bool restore = await Task.Run(() => DriverCleanStore.RestorePoint("ALYMAN - قبل تحديث التعاريف"), ct).ConfigureAwait(false);
        log.Write(restore ? LogKind.Ok : LogKind.Warn, restore
            ? "طلبت نقطة استعادة من ويندوز (إذا في وحدة من أقل من 24 ساعة، بيكتفي فيها)"
            : "ما انعملت نقطة استعادة (ممكن تكون مطفأة). النسخة الاحتياطية للتعاريف القديمة بتنعمل بكل الأحوال");

        string backup = Path.Combine(stationRoot, "Backups", "Drivers", "_BeforeUpdate_" + DateTime.Now.ToString("yyyy-MM-dd_HHmm", CultureInfo.InvariantCulture));
        var readme = new List<string> { "ALYMAN - التعاريف القديمة قبل التحديث  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            "للإرجاع: مدير الأجهزة ← الجهاز ← Roll Back Driver، أو كبسة يمين على ملف .inf ← Install", string.Empty };
        foreach (var inf in chosen.Select(u => u.CurrentInf).Where(i => i.StartsWith("oem", StringComparison.OrdinalIgnoreCase) && i.EndsWith(".inf", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            string to = Path.Combine(backup, Path.GetFileNameWithoutExtension(inf));
            Directory.CreateDirectory(to);
            await ProcessRunner.RunAsync(Sys("pnputil.exe"), ["/export-driver", inf, to], TimeSpan.FromMinutes(2), ProcessRunner.Oem, ct).ConfigureAwait(false);
            bool saved = Directory.EnumerateFiles(to, "*.inf", SearchOption.AllDirectories).Any();
            readme.Add((saved ? "SAVED    " : "FAILED   ") + inf + "  " + string.Join(" / ", chosen.Where(u => u.CurrentInf.Equals(inf, StringComparison.OrdinalIgnoreCase)).Select(u => u.Device)));
            log.Write(saved ? LogKind.Ok : LogKind.Warn, (saved ? "نسخة احتياطية: " : "ما انحفظت نسخة من: ") + inf);
        }
        if (Directory.Exists(backup)) await File.WriteAllLinesAsync(Path.Combine(backup, "READ-ME.txt"), readme, new UTF8Encoding(true), ct).ConfigureAwait(false);

        var ids = chosen.Select(u => u.UpdateId).Where(i => Guid().IsMatch(i)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        log.Write(LogKind.Progress, "تنزيل وتثبيت من ويندوز أبديت (حسب الحجم والإنترنت)…");
        var r = await Task.Run(() => WindowsUpdateDrivers.WithDriverSearch(() => Install(ids, chosen, log), ((int, int, bool)?)null, log), CancellationToken.None)
            .WaitAsync(ct).ConfigureAwait(false);
        if (r is not var (ok, bad, reboot)) { log.Write(LogKind.Bad, "ويندوز أبديت ما قبل الطلب"); return JobResult.Done(false); }

        log.Write(bad == 0 ? LogKind.Ok : LogKind.Warn, "انثبّت " + N(ok) + " · ما انثبّت " + N(bad));
        if (reboot) log.Write(LogKind.Note, "يلزم إعادة تشغيل الكمبيوتر لإكمال التثبيت");
        Volatile.Write(ref _last, Last.Where(u => !chosen.Any(c => c.UpdateId == u.UpdateId)).ToList());
        JobLink[] links = Directory.Exists(backup) ? [new JobLink("folder", backup, "افتح النسخة الاحتياطية للتعاريف القديمة")] : [];
        return new JobResult(bad == 0 && ok > 0, reboot, links);
    }

    private static (int Ok, int Bad, bool Reboot) Install(IReadOnlyList<string> ids, IReadOnlyList<PcDriverUpdate> chosen, IJobLog log)
    {
        if (ids.Count == 0) return (0, chosen.Count, false);
        var sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session") ?? throw new IOException("Windows Update Agent غير موجود");
        var collType = Type.GetTypeFromProgID("Microsoft.Update.UpdateColl") ?? throw new IOException("Windows Update Agent غير موجود");
        dynamic session = Activator.CreateInstance(sessionType)!;
        dynamic want = Activator.CreateInstance(collType)!;
        // ids are GUIDs from Windows Update itself (checked above), so the criteria cannot be anything else
        dynamic found = session.CreateUpdateSearcher().Search(string.Join(" or ", ids.Select(i => "UpdateID='" + i + "'")));
        int count = (int)found.Updates.Count;
        for (int i = 0; i < count; i++)
        {
            dynamic u = found.Updates[i];
            if (!(bool)u.EulaAccepted) u.AcceptEula();
            want.Add(u);
        }
        int n = (int)want.Count;
        if (n == 0) { log.Write(LogKind.Warn, "التعاريف ما عادت معروضة بويندوز أبديت: افحص من جديد"); return (0, chosen.Count, false); }

        dynamic downloader = session.CreateUpdateDownloader();
        downloader.Updates = want;
        downloader.Download();
        dynamic installer = session.CreateUpdateInstaller();
        installer.Updates = want;
        dynamic result = installer.Install();
        int ok = 0, bad = 0;
        for (int i = 0; i < n; i++)
        {
            string title = Convert.ToString(want[i].Title, CultureInfo.InvariantCulture) ?? string.Empty;
            int code = (int)result.GetUpdateResult(i).ResultCode;   // 2 succeeded, 3 succeeded with errors
            if (code is 2 or 3) { ok++; log.Write(LogKind.Ok, "✔ " + title); }
            else { bad++; log.Write(LogKind.Bad, "✗ " + title + " (النتيجة " + N(code) + ")"); }
        }
        return (ok, bad + Math.Max(0, chosen.Count - n), (bool)result.RebootRequired);
    }
}
