using System.Globalization;
using System.Text;
using System.Text.Json;
using Alyman.Core;
using Alyman.Core.Devices;
using Alyman.Core.Drivers;
using Alyman.Core.Makers;
using Alyman.Core.Pc;
using Microsoft.Win32;

namespace Alyman.Windows;

/// <summary>Runs <see cref="AutoHeal"/> on this PC: one broken device or all of them, every step checked in Device Manager.</summary>
public static class AutoHealer
{
    private sealed record Dev(string Id, string Name, string ClassGuid, int Code, IReadOnlyList<string> Ids);

    private static string Sys(string exe) => Path.Combine(Environment.SystemDirectory, exe);
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    /// <summary>The device as Device Manager sees it now; null when it is not connected.</summary>
    private static Dev? Get(string id)
    {
        if (DeviceProps.Look(id) is not { } d) return null;
        return new Dev(id, d.Name, DeviceProps.ClassGuid(id), d.Code, AutoHeal.Ids([.. DeviceProps.HardwareIds(id), .. DeviceProps.CompatibleIds(id)], id));
    }

    /// <summary>
    /// After a change: Windows looks again at this device's port only, then the result is read once its install is
    /// done. Never a whole-PC rescan (it froze the mouse for seconds at every phone, see DeviceProps.Reenumerate).
    /// </summary>
    /// <param name="parent">Where the device hangs, read before a repair removed it (a removed device has no parent to ask).</param>
    private static async Task<Dev?> RescanAsync(string id, string? parent, CancellationToken ct)
    {
        await Task.Run(() =>
        {
            if (!DeviceProps.Reenumerate(DeviceProps.ParentId(id) ?? parent ?? string.Empty))
                AppLog.Info("إعادة الاكتشاف: ما في منفذ محدد لـ " + id);
            DeviceProps.WaitInstalls(TimeSpan.FromSeconds(20));
        }, ct).ConfigureAwait(false);
        await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
        return await Task.Run(() => Get(id), ct).ConfigureAwait(false);
    }

    private static Task<ProcessResult> PnpAsync(CancellationToken ct, params string[] args) =>
        ProcessRunner.RunAsync(Sys("pnputil.exe"), args, TimeSpan.FromSeconds(60), ProcessRunner.Oem, ct);

    /// <summary>Drops the class filters whose driver service is gone (the Code 19 / 31 / 39 cause). Never a working filter.</summary>
    private static List<string> RepairClassFilters(string classGuid)
    {
        var done = new List<string>();
        if (!Guid.TryParse(classGuid, out _) || classGuid.Length != 38) return done;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + classGuid, writable: true);
            if (k is null) return done;
            foreach (var f in new[] { "UpperFilters", "LowerFilters" })
            {
                string[] values = k.GetValue(f) switch { string[] many => many, string one => [one], _ => [] };
                var plan = Mtp.PlanFilters(values, wpdClass: false, ServiceExists);
                if (!plan.Changes) continue;
                if (plan.Keep.Count > 0) k.SetValue(f, plan.Keep.ToArray(), RegistryValueKind.MultiString);
                else k.DeleteValue(f, throwOnMissingValue: false);
                done.Add(f + ": " + string.Join(", ", plan.Drop));
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return done;
    }

    private static bool ServiceExists(string name)
    {
        if (name.IndexOfAny(['\\', '/']) >= 0) return false;
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name);
        return k is not null;
    }

    /// <summary>A phone interface worth binding a trusted Windows driver to: a USB device from a phone maker, or a known phone mode.</summary>
    private static bool IsPhoneInterface(Dev d)
    {
        if (!d.Id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase)) return false;
        string[] parts = d.Id.Split('\\');
        return PhoneModes.Identify(d.Id, d.Ids) is not null || (parts.Length > 1 && Mtp.IsPhoneUsbKey(parts[1]));
    }

    private static string NeedFile(string stationRoot) => Path.Combine(stationRoot, "logs", "Driver-Needed.json");

    /// <summary>Devices auto-heal could not fix, newest first.</summary>
    public static IReadOnlyList<NeededDriver> Needs(string stationRoot) => ReadNeeds(NeedFile(stationRoot)).OrderByDescending(n => n.At).ToList();

    /// <summary>Drops one device from the list (the technician solved it another way); false when it is not there.</summary>
    public static bool ForgetNeed(string stationRoot, string id)
    {
        string file = NeedFile(stationRoot);
        var list = ReadNeeds(file);
        if (!list.Any(n => n.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) return false;
        WriteNeeds(file, AutoHeal.Forget(list, id));
        return true;
    }

    private static List<NeededDriver> ReadNeeds(string file)
    {
        try
        {
            var list = File.Exists(file) ? JsonSerializer.Deserialize<List<NeededDriver>>(File.ReadAllText(file, Encoding.UTF8), Json) ?? [] : [];
            return list.Where(n => n is { Id: not null, Name: not null, Mode: not null, Hw: not null, State: not null, Catalog: not null }).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    private static void WriteNeeds(string file, IReadOnlyList<NeededDriver> list)
    {
        try
        {
            SafeFile.Put(file, JsonSerializer.Serialize(list, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Heals one device (its instance ID) or, with null, every device with a yellow mark now.</summary>
    /// <param name="gentle">
    /// Started by itself on connect (nobody clicked): a phone that already has a driver is left alone, and no phone is
    /// removed or restarted, so a flashing tool that is working on it now is never cut off (see AutoHeal.AutoMayTouch).
    /// </param>
    public static Task<JobResult> HealAsync(string stationRoot, string? instanceId, IJobLog log, CancellationToken ct, bool gentle = false) =>
        RunAsync(stationRoot, instanceId is null ? null : [instanceId], gentle, web: true, log, ct);

    /// <summary>Heals just these devices. Without <paramref name="web"/> only what is on this PC is tried (the internet was asked already, or is not there).</summary>
    public static Task<JobResult> HealTheseAsync(string stationRoot, IReadOnlyList<string> instanceIds, bool web, IJobLog log, CancellationToken ct) =>
        RunAsync(stationRoot, instanceIds, gentle: false, web, log, ct);

    private static async Task<JobResult> RunAsync(string stationRoot, IReadOnlyList<string>? only, bool gentle, bool web, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        log.Write(LogKind.Head, "الإصلاح التلقائي: كل خطوة بتتأكد من مدير الأجهزة");
        if (gentle)
        {
            // a phone that was just plugged shows "no driver" for a few seconds while Windows itself installs one:
            // let Windows finish first, so nothing runs beside its own install (and most of the time nothing is needed)
            log.Write(LogKind.Progress, "استنّى ويندوز يخلّص تركيب التعريف تبعه أول…");
            await Task.Run(() => DeviceProps.WaitInstalls(TimeSpan.FromSeconds(25)), ct).ConfigureAwait(false);
        }
        string needFile = NeedFile(stationRoot);
        var needs = ReadNeeds(needFile);
        IReadOnlyList<string> targets;
        if (only is not null) targets = only;
        else
        {
            var problems = await Task.Run(PcInfo.Problems, ct).ConfigureAwait(false);
            foreach (var p in problems.Where(p => p.Minor is not null))
            {
                log.Write(LogKind.Info, "تنبيه خفيف، مش عطل: " + (p.Name.Length > 0 ? p.Name : p.InstanceId));
                log.Write(LogKind.Note, "  " + p.Minor);
                needs = [.. AutoHeal.Forget(needs, p.InstanceId)];
            }
            targets = problems.Where(p => p.Minor is null).Select(p => p.InstanceId).ToList();
        }
        if (targets.Count == 0)
        {
            WriteNeeds(needFile, needs);
            log.Write(LogKind.Ok, "ما في عطل حقيقي بدّه إصلاح");
            return JobResult.Done(true);
        }

        string driversDir = Path.Combine(stationRoot, "Drivers");
        // written with every device, so what was found out is not lost when the repair is stopped half way
        void Keep(IReadOnlyList<NeededDriver> list) { needs = [.. list]; WriteNeeds(needFile, needs); }
        void Forget(string gone) => Keep(AutoHeal.Forget(needs, gone));
        Keep(needs);
        var links = new List<JobLink>();
        int healed = 0, left = 0, notDriver = 0, leftAlone = 0;
        bool restart = false;
        using var pcMaker = new MakerStore(stationRoot);      // keeps what it opened: one package often serves several parts

        foreach (var id in targets)
        {
            ct.ThrowIfCancellationRequested();
            var dev = await Task.Run(() => Get(id), ct).ConfigureAwait(false);
            if (dev is null) { log.Write(LogKind.Note, "انفصل قبل الإصلاح: " + id); continue; }
            string? maker = UsbIds.Default.Describe(dev.Ids.Count > 0 ? dev.Ids[0] : id);
            string name = dev.Name.Length > 0 ? dev.Name : maker ?? "جهاز غير معروف";
            if (dev.Code == 0) { log.Write(LogKind.Ok, "شغّال أصلاً: " + name); Forget(id); continue; }

            // a mark that stops nothing (HDMI sound of the graphics card, a spare interface of a working mouse): not a job for drivers
            if (await Task.Run(() => PcInfo.MinorFor(id, dev.Name, dev.Ids), ct).ConfigureAwait(false) is { } minor)
            {
                log.Write(LogKind.Info, "تنبيه خفيف، مش عطل: " + name);
                log.Write(LogKind.Note, "  " + minor);
                Forget(id);
                notDriver++;
                continue;
            }

            var mode = PhoneModes.Identify(id, dev.Ids);
            string? parent = await Task.Run(() => DeviceProps.ParentId(id), ct).ConfigureAwait(false);
            if (gentle && !AutoHeal.AutoMayTouch(id, dev.Code, dev.Ids))
            {
                log.Write(LogKind.Info, "ما لمسته تلقائياً: " + name + (mode is null ? string.Empty : "  [" + mode.Label + "]"));
                log.Write(LogKind.Note, "  إله تعريف (رمز " + N(dev.Code) + ")، وممكن أداة تانية عم تشتغل عليه هلّق. لإصلاحه: اكبس «إصلاح» جنبه");
                leftAlone++;
                continue;
            }
            var started = System.Diagnostics.Stopwatch.StartNew();
            var (meaning, _) = DeviceProblem.Explain(dev.Code);
            log.Write(LogKind.Head, "■ " + name + (mode is null ? string.Empty : "  [" + mode.Label + "]") + "  ·  رمز " + N(dev.Code) + ": " + meaning);
            if (dev.Ids.Count > 0) log.Write(LogKind.Info, "  المعرّف: " + dev.Ids[0]);
            if (maker is not null && maker != name) log.Write(LogKind.Info, "  الصانع: " + maker);
            var action = AutoHeal.ActionFor(dev.Code);

            // not a driver problem: no driver hunting and no "driver needed" record
            if (!AutoHeal.NeedsDriverWork(action))
            {
                if (dev.Code == 47)
                {
                    await PnpAsync(ct, "/restart-device", id).ConfigureAwait(false);
                    await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
                    if (await Task.Run(() => Get(id), ct).ConfigureAwait(false) is { Code: 0 })
                    { log.Write(LogKind.Ok, "  رجع شغّال (كان مجهَّز للإزالة الآمنة)"); healed++; Forget(id); continue; }
                }
                log.Write(LogKind.Warn, "  مش مشكلة تعريف");
                log.Write(LogKind.Note, "  " + AutoHeal.Advice(action));
                restart |= action == HealAction.Reboot;
                Forget(id);
                notDriver++;
                continue;
            }

            Dev? now = dev;
            bool fixedIt = false;

            // 1) the repair that matches the code
            // on its own, a phone is never removed or restarted: only given the driver it lacks
            if ((action is HealAction.Reinstall or HealAction.Filters or HealAction.Enable or HealAction.Restart) && !(gentle && mode is not null))
            {
                log.Write(LogKind.Progress, "الخطوة 1: إصلاح حسب نوع العطل…");
                switch (action)
                {
                    case HealAction.Enable: await PnpAsync(ct, "/enable-device", id).ConfigureAwait(false); break;
                    case HealAction.Restart: await PnpAsync(ct, "/restart-device", id).ConfigureAwait(false); break;
                    case HealAction.Filters:
                        var dropped = await Task.Run(() => RepairClassFilters(dev.ClassGuid), ct).ConfigureAwait(false);
                        foreach (var x in dropped) log.Write(LogKind.Ok, "  فلتر يتيم انشال: " + x);
                        if (dropped.Count == 0) await PnpAsync(ct, "/remove-device", id).ConfigureAwait(false);
                        break;
                    default: await PnpAsync(ct, "/remove-device", id).ConfigureAwait(false); break;
                }
                now = await RescanAsync(id, parent, ct).ConfigureAwait(false);
                if (now is { Code: 0 }) { log.Write(LogKind.Ok, "  الخطوة 1 حلّتها"); fixedIt = true; }
            }

            // 2) a phone interface of a known kind: bind the trusted, signed Windows driver to it
            var kind = Mtp.Guess(dev.Ids, dev.Name);
            if (!fixedIt && now is not null && kind != BindKind.None && (IsPhoneInterface(dev) || Mtp.AnyBrand(kind, dev.Ids)))
            {
                string? bindInf = DriverBind.InfFor(kind);
                if (bindInf is null && kind is BindKind.Adb or BindKind.Fastboot)
                {
                    // a fresh PC has no ADB driver at all: fetch Google's (WHQL, from Microsoft) once, then it serves every brand
                    log.Write(LogKind.Progress, "الخطوة 2: تعريف ADB الرسمي (Google، موقّع من مايكروسوفت)…");
                    var (got, _) = await ModeDriverStore.AddAsync(stationRoot, ModeDriverStore.GoogleAdb, web, log, ct).ConfigureAwait(false);
                    if (got == WebOutcome.Fixed) bindInf = await Task.Run(() => DriverBind.InfFor(kind), ct).ConfigureAwait(false);
                    if (bindInf is null) log.Write(LogKind.Info, "  ما قدرت جيب تعريف ADB" + (got == WebOutcome.Offline ? ": ما في إنترنت" : string.Empty));
                }
                if (bindInf is not null)
                {
                    log.Write(LogKind.Progress, "الخطوة 2: ربط تعريف موثوق (" + Mtp.Title(kind) + ")…");
                    string? why = await Task.Run(() => DriverBind.Bind(id, bindInf, Mtp.DescriptionFor(kind)), ct).ConfigureAwait(false);
                    if (why is not null) log.Write(LogKind.Info, "  ويندوز رفض الربط: " + why);
                    await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
                    now = await Task.Run(() => Get(id), ct).ConfigureAwait(false);
                    if (now is { Code: 0 }) { log.Write(LogKind.Ok, "  الخطوة 2 حلّتها: " + Mtp.Title(kind)); fixedIt = true; }
                }
            }

            // 3) the shop's own Drivers folder: only INF files that name this device
            var keys = AutoHeal.Keys(dev.Ids);
            if (!fixedIt && now is not null)
            {
                log.Write(LogKind.Progress, "الخطوة 3: تعريف من خزنة اليمان ومجلد Drivers وأدوات التفليش على الكمبيوتر…");
                var infs = await LocalDrivers.FindAsync(stationRoot, keys, log, ct).ConfigureAwait(false);
                if (infs.Count == 0) log.Write(LogKind.Info, "  ما في تعريف لهالجهاز بالخزنة ولا بمجلد Drivers ولا بأدوات الكمبيوتر");
                else
                {
                    LocalDrivers.WarnIfUnsigned(infs, log);
                    foreach (var inf in infs)
                    {
                        ct.ThrowIfCancellationRequested();
                        var r = await ProcessRunner.RunAsync(Sys("pnputil.exe"), ["/add-driver", inf.Path, "/install"], TimeSpan.FromMinutes(3), ProcessRunner.Oem, ct).ConfigureAwait(false);
                        string leaf = inf.Label;
                        if (InstallResult.PnpAddOk(r.ExitCode)) { log.Write(LogKind.Ok, "  انضاف للنظام: " + leaf); restart |= InstallResult.PnpNeedsRestart(r.ExitCode); }
                        else log.Write(LogKind.Warn, "  ويندوز رفض: " + leaf + " (رمز " + N(r.ExitCode) + ")" + (Unsigned(r) ? ": غير موقّع" : string.Empty));
                    }
                    now = await RescanAsync(id, parent, ct).ConfigureAwait(false);
                    if (now is { Code: 0 })
                    {
                        log.Write(LogKind.Ok, "  الخطوة 3 حلّتها");
                        fixedIt = true;
                        await Task.Run(() => LocalDrivers.Learn(stationRoot, infs, log, ct), ct).ConfigureAwait(false);
                    }
                }
            }

            // 3b) Unisoc / Rockchip: signed by Microsoft but in no Microsoft library, so this comes before asking there
            if (web && !fixedIt && now is not null && SignedPackages.For(dev.Ids) is { } package)
            {
                log.Write(LogKind.Progress, "الخطوة 3ب: تعريف " + package.Name + " الرسمي…");
                if (await SignedPackageStore.StageAsync(stationRoot, package, dev.Ids, log, ct).ConfigureAwait(false) == WebOutcome.Fixed)
                {
                    now = await RescanAsync(id, parent, ct).ConfigureAwait(false);
                    if (now is { Code: 0 }) { log.Write(LogKind.Ok, "  الخطوة 3ب حلّتها: تعريف الشركة موقّع من مايكروسوفت"); fixedIt = true; }
                }
            }

            // 4) the Microsoft Update Catalog: answers in seconds and has far more signed drivers than Windows Update offers this PC
            bool offline = false;
            if (web && !fixedIt && now is not null && dev.Ids.Count > 0)
            {
                log.Write(LogKind.Progress, "الخطوة 4: مكتبة تعاريف مايكروسوفت على الإنترنت…");
                // a part of the PC: the exact driver Windows itself would choose for it, however deep it is in the library
                var part = mode is null ? await Task.Run(() => DeviceProps.Part(id), ct).ConfigureAwait(false) : null;
                WebOutcome found;
                if (part is not null && PcParts.Need(part) == PartNeed.Missing)
                {
                    (found, bool again) = await PcCatalog.FixAsync(stationRoot, part, async () => (await RescanAsync(id, parent, ct).ConfigureAwait(false))?.Code, log, ct).ConfigureAwait(false);
                    restart |= again;
                }
                else found = await CatalogFetcher.FixAsync(dev.Ids, driversDir, async () => (await RescanAsync(id, parent, ct).ConfigureAwait(false))?.Code, log, ct).ConfigureAwait(false);
                if (found == WebOutcome.Fixed) { log.Write(LogKind.Ok, "  الخطوة 4 حلّتها: تعريف رسمي موقّع من مايكروسوفت"); fixedIt = true; }
                else if (found == WebOutcome.Gone) now = null;
                offline = found == WebOutcome.Offline;
            }

            // 4b) Huawei / Honor: the maker's own site (WHQL drivers taken out of its PC suite)
            if (web && !fixedIt && now is not null && !offline && VendorSuites.For(dev.Ids) is { } suite)
            {
                log.Write(LogKind.Progress, "الخطوة 4ب: موقع " + suite.Name + " الرسمي…");
                var fromMaker = await VendorSuiteStore.StageAsync(stationRoot, suite, log, ct).ConfigureAwait(false);
                if (fromMaker == WebOutcome.Fixed)
                {
                    now = await RescanAsync(id, parent, ct).ConfigureAwait(false);
                    if (now is { Code: 0 }) { log.Write(LogKind.Ok, "  الخطوة 4ب حلّتها: تعريف الشركة الرسمي موقّع من مايكروسوفت"); fixedIt = true; }
                }
                else if (fromMaker == WebOutcome.Offline) offline = true;
            }

            // 5) Windows Update: slower, the last resort; pointless without internet
            if (web && !fixedIt && now is not null && dev.Ids.Count > 0 && !offline)
            {
                log.Write(LogKind.Progress, "الخطوة 5: ويندوز أبديت (ممكن ياخد دقيقة)…");
                int got = await WindowsUpdateDrivers.InstallForAsync(id, dev.Ids, log, ct).ConfigureAwait(false);
                if (got > 0)
                {
                    now = await RescanAsync(id, parent, ct).ConfigureAwait(false);
                    if (now is { Code: 0 }) { log.Write(LogKind.Ok, "  الخطوة 5 حلّتها: تعريف رسمي"); fixedIt = true; }
                }
                else if (got == 0) log.Write(LogKind.Info, "  ويندوز أبديت ما عنده تعريف لهالمعرّف");
            }
            else if (offline && !fixedIt && now is not null) log.Write(LogKind.Warn, "  ما في إنترنت: ويندوز أبديت ومكتبة مايكروسوفت ما بيشتغلوا");

            // 6) a part of a Dell, HP, Lenovo or ASUS that Microsoft has nothing for: its maker's own site
            if (web && !fixedIt && now is not null && !offline && mode is null && await Task.Run(MakerSite.Model, ct).ConfigureAwait(false) is { Maker: not PcMaker.None } model
                && await Task.Run(() => DeviceProps.Part(id), ct).ConfigureAwait(false) is { } own && PcParts.Need(own) == PartNeed.Missing)
            {
                log.Write(LogKind.Progress, "الخطوة 6: موقع " + model.MakerName + " الرسمي (" + model.Name + ")…");
                var (site, again) = await pcMaker.FixAsync(model, own, async () => (await RescanAsync(id, parent, ct).ConfigureAwait(false))?.Code, log, ct).ConfigureAwait(false);
                restart |= again;
                if (site == WebOutcome.Fixed) { log.Write(LogKind.Ok, "  الخطوة 6 حلّتها: تعريف " + model.MakerName + " الرسمي موقّع من مايكروسوفت"); fixedIt = true; }
                else if (site == WebOutcome.Gone) now = null;
            }

            if (fixedIt)
            {
                healed++;
                Forget(id);
                log.Write(LogKind.Ok, "✔ انحلّت: " + name + " (" + N((int)Math.Ceiling(started.Elapsed.TotalSeconds)) + " ثانية)");
                continue;
            }
            if (now is null)
            {
                // a phone that changes mode (BROM → Preloader…) drops off mid-repair; what was installed works on the next connect
                log.Write(LogKind.Note, "  الجهاز انفصل (أو بدّل وضعه) أثناء الإصلاح. التوصيلة الجاية بتتعرّف");
                continue;
            }

            left++;
            string first = dev.Ids.Count > 0 ? dev.Ids[0] : id;
            string catalog = AutoHeal.CatalogUrl(first);
            Keep(AutoHeal.Remember(needs, new NeededDriver(id, name, mode?.Label ?? string.Empty, dev.Ids, AutoHeal.State(now.Code), DateTime.Now, catalog)));
            if (links.Count < 4) links.Add(new JobLink("url", catalog, "دوّر على تعريف " + Short(name) + " بمكتبة مايكروسوفت"));
            log.Write(LogKind.Bad, "ما لقيت تعريف لـ " + name + (web && !offline ? ": لا بالخزنة ولا بمكتبة مايكروسوفت ولا بويندوز أبديت" : " بالموجود على هالكمبيوتر"));
            if (mode is { BroughtBy.Length: > 0 })
                log.Write(LogKind.Note, "  ما حدا ناشر تعريف موقّع لهالوضع: بيجي مع " + mode.BroughtBy + ". ثبّتها على هالكمبيوتر، ووصّل الجهاز مرة تانية: أداتنا بتلاقي تعريفها لحالها وبتحفظه بالخزنة");
            else log.Write(LogKind.Note, mode is { Family: not DriverFamily.None }
                ? "  جرّب تعريف الشركة من صفحة «تعاريف الجوال»، أو حط التعريف بخزنة اليمان (_Inbox ← استورد) وأعد الإصلاح"
                : "  نزّل التعريف من مكتبة مايكروسوفت (الرابط تحت) أو من الشركة، حطه بخزنة اليمان (_Inbox ← استورد) وأعد الإصلاح");
        }

        links.Add(new JobLink("folder", driversDir, "افتح مجلد Drivers"));
        Directory.CreateDirectory(driversDir);
        log.Write(left == 0 ? LogKind.Ok : LogKind.Warn, "انحلّ " + N(healed) + " · ما انحلّ " + N(left) + (notDriver > 0 ? " · مش مشكلة تعريف " + N(notDriver) : string.Empty)
            + (leftAlone > 0 ? " · تركته لإيدك " + N(leftAlone) : string.Empty));
        if (restart) log.Write(LogKind.Note, "يلزم إعادة تشغيل الكمبيوتر لإكمال التثبيت");
        return new JobResult(left == 0, restart, links);
    }

    private static bool Unsigned(ProcessResult r) =>
        r.ExitCode == unchecked((int)0xE000022F)   /* no catalog for an OEM INF: not signed */ || r.Lines.Any(l => l.Contains("signature", StringComparison.OrdinalIgnoreCase) || l.Contains("توقيع", StringComparison.Ordinal));

    private static string Short(string s) => s.Length <= 28 ? s : s[..27] + "…";
}
