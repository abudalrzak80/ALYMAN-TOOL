using System.Text.RegularExpressions;
using Alyman.Core;
using Alyman.Core.Drivers;

namespace Alyman.Windows;

/// <summary>One kept driver and how its phone stands now. InstanceId is empty while the phone is not plugged in.</summary>
/// <param name="Working">The driver the phone has now works (Device Manager code 0).</param>
public sealed record GuardRow(GuardEntry Entry, string State, string InstanceId, string NowDescription, string NowProvider, bool Working = false);

/// <summary>
/// The driver guard on this PC (see <see cref="DriverGuard"/>): learns each working phone driver, notices when
/// Windows swaps it, and puts it back. The memory is Drivers\driver-guard.json at the station.
/// </summary>
public static class GuardStore
{
    private static readonly object Gate = new();

    /// <summary>Swaps already written to the log: one line per swap, not one per USB change.</summary>
    private static readonly HashSet<string> Told = new(StringComparer.OrdinalIgnoreCase);

    public static string FilePath(string stationRoot) => Path.Combine(stationRoot, "Drivers", DriverGuard.FileName);

    private static readonly ShopFile<GuardFile> Kept = new("حارس التعاريف", FilePath, DriverGuard.IsGood, DriverGuard.Parse, DriverGuard.Serialize);

    public static GuardFile Read(string stationRoot) => Kept.Read(stationRoot);

    /// <summary>Takes in what an earlier copy of the file has and this one misses. Throws on a disk problem.</summary>
    public static void Join(string stationRoot, GuardFile copy)
    {
        lock (Gate) Kept.Change(stationRoot, here => DriverGuard.Join(here, copy));
    }

    private static void Write(string stationRoot, GuardFile file)
    {
        try { Kept.Write(stationRoot, file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Warn("حارس التعاريف: ما قدرت احفظ الملف: " + e.Message); }
    }

    private static string Label(UsbDevice d) =>
        (d.Model.Length > 0 ? d.Model + " · " : string.Empty) + (d.Phone?.Label ?? d.Name);

    private static string Word(GuardState s) => s switch
    {
        GuardState.Protected => "protected",
        GuardState.Updated => "protected",
        GuardState.Other => "other",
        _ => "replaced",
    };

    /// <summary>
    /// Called when the USB list changes. Learns the working vendor drivers of the phones that are plugged in, quietly
    /// keeps a maker's own newer package, and returns the phones whose kept driver was swapped (replaced or other).
    /// </summary>
    public static IReadOnlyList<GuardRow> Observe(string stationRoot, IReadOnlyList<UsbDevice> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        var swapped = new List<GuardRow>();
        lock (Gate)
        {
            GuardFile file;
            try { file = Kept.ReadToChange(stationRoot); }
            catch (ShopFileBusyException) { return swapped; }        // looked at again with the next device
            var start = file;
            var phones = devices.Where(d => d.Phone is not null).ToList();
            var notPhones = UsbLinkReader.NotPhones(phones.Select(d => d.InstanceId));
            foreach (var d in phones)
            {
                if (Alyman.Core.Devices.UsbLinkAdvice.PhoneKey(d.InstanceId) is { } whole && notPhones.Contains(whole)) continue;
                if (DriverGuard.Key(d.InstanceId) is not { } key || DeviceProps.Binding(d.InstanceId, d.ErrorCode) is not { } now) continue;
                var kept = DriverGuard.Find(file, key);
                if (kept is null)
                {
                    if (DriverGuard.ShouldLearn(now))
                    {
                        file = DriverGuard.Learn(file, key, Label(d), now, DateTime.Now);
                        AppLog.Info("حارس التعاريف: انحفظ تعريف " + Label(d) + " (" + now.Description + " · " + now.Provider + " " + now.Version + ")");
                    }
                    continue;
                }
                var state = DriverGuard.Judge(kept, now);
                if (state == GuardState.Updated) file = DriverGuard.Learn(file, key, Label(d), now, DateTime.Now);
                else if (state is GuardState.Replaced or GuardState.Other)
                {
                    swapped.Add(new GuardRow(kept, Word(state), d.InstanceId, now.Description, now.Provider, now.Code == 0));
                    if (Told.Add(d.InstanceId + "|" + now.Inf))
                        AppLog.Warn("حارس التعاريف: تعريف " + kept.Label + " انبدّل: كان «" + kept.Description + "» وصار «"
                                + (now.Description.Length > 0 ? now.Description : "بدون تعريف") + "»");
                }
            }
            if (!ReferenceEquals(file, start)) Write(stationRoot, file);
        }
        return swapped;
    }

    /// <summary>Every kept driver, with the state of its phone if it is plugged in now.</summary>
    public static IReadOnlyList<GuardRow> Rows(string stationRoot)
    {
        var file = Read(stationRoot);
        var present = UsbScanner.Scan().Where(d => d.Phone is not null).ToList();
        var rows = new List<GuardRow>();
        foreach (var e in file.Entries)
        {
            var d = present.FirstOrDefault(p => string.Equals(DriverGuard.Key(p.InstanceId), e.Key, StringComparison.OrdinalIgnoreCase));
            var now = d is null ? null : DeviceProps.Binding(d.InstanceId, d.ErrorCode);
            rows.Add(now is null
                ? new GuardRow(e, "absent", string.Empty, string.Empty, string.Empty)
                : new GuardRow(e, Word(DriverGuard.Judge(e, now)), d!.InstanceId, now.Description, now.Provider, now.Code == 0));
        }
        return rows;
    }

    /// <summary>
    /// After any job that may change drivers (install, repair, heal, clean…): the guard follows what the job did, so it
    /// never undoes it. A working vendor driver the job put on a phone becomes the kept one. When the job switched a
    /// phone to Windows' own driver on purpose (<paramref name="deliberate"/>: driver binding, MTP repair, cleaning),
    /// that phone is no longer guarded.
    /// </summary>
    public static void Follow(string stationRoot, bool deliberate)
    {
        var present = UsbScanner.Scan().Where(d => d.Phone is not null).ToList();
        lock (Gate)
        {
            var file = Kept.ReadToChange(stationRoot);
            var start = file;
            foreach (var d in present)
            {
                if (DriverGuard.Key(d.InstanceId) is not { } key || DriverGuard.Find(file, key) is not { } kept) continue;
                if (DeviceProps.Binding(d.InstanceId, d.ErrorCode) is not { } now || DriverGuard.Judge(kept, now) == GuardState.Protected) continue;
                if (DriverGuard.ShouldLearn(now)) file = DriverGuard.Learn(file, key, kept.Label, now, DateTime.Now);
                else if (deliberate && now.Code == 0)
                {
                    file = DriverGuard.Forget(file, key);
                    AppLog.Info("حارس التعاريف: " + kept.Label + " انتقل لتعريف ويندوز بإصلاح مقصود، ما عاد محمي");
                }
            }
            if (!ReferenceEquals(file, start)) Write(stationRoot, file);
        }
    }

    public static bool Forget(string stationRoot, string key)
    {
        lock (Gate)
        {
            var file = Kept.ReadToChange(stationRoot);
            if (DriverGuard.Find(file, key) is null) return false;
            Write(stationRoot, DriverGuard.Forget(file, key));
            AppLog.Info("حارس التعاريف: انشال " + key);
            return true;
        }
    }

    /// <summary>Keeps the driver the plugged-in phone has now instead (the technician chose another tool's driver).</summary>
    public static bool Accept(string stationRoot, string key)
    {
        var d = UsbScanner.Scan().FirstOrDefault(p => p.Phone is not null && DriverGuard.Key(p.InstanceId) == key);
        if (d is null || DeviceProps.Binding(d.InstanceId, d.ErrorCode) is not { } now || !DriverGuard.ShouldLearn(now)) return false;
        lock (Gate) Write(stationRoot, DriverGuard.Learn(Kept.ReadToChange(stationRoot), key, Label(d), now, DateTime.Now));
        AppLog.Info("حارس التعاريف: صار المحفوظ لـ " + Label(d) + " هو «" + now.Description + "»");
        return true;
    }

    /// <summary>Puts the kept driver back on the plugged-in phone: from Windows' driver store, else from the vault.</summary>
    public static async Task<JobResult> RestoreAsync(string stationRoot, string key, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        var kept = DriverGuard.Find(Read(stationRoot), key);
        if (kept is null)
        {
            // a repair changed this driver on purpose in the meantime, and the guard followed it
            log.Write(LogKind.Ok, "الحارس ما عاد بيحمي هالتعريف: انتغيّر بإصلاح مقصود، فما في شي لرجّعه");
            return JobResult.Done(true);
        }
        log.Write(LogKind.Head, "إرجاع التعريف المحفوظ: " + kept.Label);
        log.Write(LogKind.Info, "المحفوظ: " + kept.Description + " · " + kept.Provider + " " + kept.Version);
        var devices = (await Task.Run(UsbScanner.Scan, ct).ConfigureAwait(false)).Where(d => DriverGuard.Key(d.InstanceId) == key).ToList();
        if (devices.Count == 0)
        {
            log.Write(LogKind.Warn, "الجوال مش موصول بهالوضع هلّق. وصّله بنفس الوضع وجرّب مرة تانية");
            return JobResult.Done(false);
        }

        var exact = new Regex("^" + Regex.Escape(kept.Description) + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        bool all = true;
        foreach (var d in devices)
        {
            ct.ThrowIfCancellationRequested();
            // another repair may have put it back already: then there is nothing to do
            if (DeviceProps.Binding(d.InstanceId, d.ErrorCode) is { } before && DriverGuard.Judge(kept, before) is GuardState.Protected or GuardState.Updated && d.ErrorCode == 0)
            {
                log.Write(LogKind.Ok, "  التعريف المحفوظ شغّال أصلاً، ما في شي لاعمله");
                continue;
            }
            string inf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", kept.Inf);
            string? why = File.Exists(inf)
                ? await Task.Run(() => DriverBind.Bind(d.InstanceId, inf, exact), ct).ConfigureAwait(false)
                : "الحزمة انمسحت من مخزن ويندوز";
            if (why is null) log.Write(LogKind.Ok, "  رجع من مخزن ويندوز (" + kept.Inf + ")");
            else
            {
                log.Write(LogKind.Note, "  " + why + ". بدوّر بالخزنة…");
                why = await FromVaultAsync(stationRoot, d.InstanceId, exact, log, ct).ConfigureAwait(false);
            }
            if (why is not null) { log.Write(LogKind.Bad, "  ما قدرت رجّعه: " + why); all = false; continue; }

            await Task.Delay(1500, ct).ConfigureAwait(false);
            // kept again only when the phone really works on it now
            var after = (await Task.Run(UsbScanner.Scan, ct).ConfigureAwait(false)).FirstOrDefault(x => x.InstanceId.Equals(d.InstanceId, StringComparison.OrdinalIgnoreCase));
            var now = after is null ? null : DeviceProps.Binding(d.InstanceId, after.ErrorCode);
            if (after is not null && after.ErrorCode != 0)
            {
                log.Write(LogKind.Warn, "  انربط، بس الجهاز لسّا فيه مشكلة رقم " + after.ErrorCode + ". افصل الجوال ورجّع وصله");
                all = false;
            }
            if (now is not null && DriverGuard.ShouldLearn(now))
            {
                lock (Gate) Write(stationRoot, DriverGuard.Learn(Kept.ReadToChange(stationRoot), key, kept.Label, now, DateTime.Now));
                log.Write(LogKind.Ok, "  صار شغّال على: " + now.Description + " · " + now.Provider + " " + now.Version);
            }
        }
        if (!all) log.Write(LogKind.Note, "جرّب «إصلاح تلقائي» من صفحة «الكمبيوتر»، أو حط تعريف الجوال بالخزنة");
        return JobResult.Done(all);
    }

    private static async Task<string?> FromVaultAsync(string stationRoot, string instanceId, Regex exact, IJobLog log, CancellationToken ct)
    {
        var ids = DeviceProps.HardwareIds(instanceId);
        if (ids.Count == 0) return "ما قدرت اقرأ معرّفات الجهاز";
        var keys = Alyman.Core.Pc.AutoHeal.Keys(ids);     // the same normalised IDs every other vault lookup uses
        var hits = await Task.Run(() => VaultStore.FindFor(stationRoot, keys, log, ct), ct).ConfigureAwait(false);
        if (hits.Count == 0) return "مش موجود بالخزنة";
        var any = new Regex(".", RegexOptions.CultureInvariant);
        foreach (var (pkg, inf) in hits)
        {
            // the same driver name first; else the first one of that package made for this phone's IDs
            string? why = await Task.Run(() => DriverBind.Bind(instanceId, inf, exact), ct).ConfigureAwait(false);
            if (why is not null) why = await Task.Run(() => DriverBind.Bind(instanceId, inf, any), ct).ConfigureAwait(false);
            if (why is null) { log.Write(LogKind.Ok, "  رجع من الخزنة: «" + pkg.Name + "»"); return null; }
            log.Write(LogKind.Note, "  «" + pkg.Name + "»: " + why);
        }
        return "ولا حزمة بالخزنة انقبلت";
    }
}
