using System.Globalization;
using System.Reflection;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alyman.Core;
using Alyman.Core.Devices;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;
using Microsoft.Win32;

namespace Alyman.Windows;

/// <summary>
/// Moves the shop to a new PC (or back after a format). On the old PC: one folder on a USB drive that is a whole
/// station (the tool, the vault, Drivers, Tools, reports, a copy of every driver, the list of programs). On the new
/// PC: run the tool from that folder and one job puts it all back.
/// </summary>
public static class ShopKitStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly UTF8Encoding Utf8Bom = new(encoderShouldEmitUTF8Identifier: true);

    public static string ManifestPath(string stationRoot) => Path.Combine(stationRoot, ShopKit.ManifestName);

    /// <summary>The kit this station was made from, or null (not a kit, or kit.json unreadable).</summary>
    public static KitManifest? Read(string stationRoot)
    {
        string path = ManifestPath(stationRoot);
        if (!File.Exists(path)) return null;
        try
        {
            if (JsonSerializer.Deserialize<KitManifest>(File.ReadAllText(path), Json) is not { } k) return null;
            // written by us, but a file on a USB stick can be edited: nothing in it may be null below
            return k with
            {
                Machine = k.Machine ?? string.Empty,
                Source = k.Source ?? string.Empty,
                Windows = k.Windows ?? string.Empty,
                AppVersion = k.AppVersion ?? string.Empty,
                DriverBackup = k.DriverBackup ?? string.Empty,
                Apps = (k.Apps ?? []).Where(a => a is not null && !string.IsNullOrWhiteSpace(a.Name))
                    .Select(a => a with { Version = a.Version ?? string.Empty, Publisher = a.Publisher ?? string.Empty }).ToList(),
            };
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    /// <summary>This Windows on this PC: the machine name and a fingerprint of the Windows install.</summary>
    public static string Here()
    {
        string guid = string.Empty;
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var k = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            guid = k?.GetValue("MachineGuid") as string ?? string.Empty;
        }
        catch (Exception e) when (e is SecurityException or IOException or UnauthorizedAccessException) { }
        // only a short hash of the install id goes into the kit, never the id itself
        string install = guid.Length == 0 ? string.Empty : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(guid)))[..12];
        return ShopKit.Here(Environment.MachineName, install);
    }

    private static string RestoredPath(string stationRoot) => Path.Combine(stationRoot, ShopKit.RestoredName);

    private static List<string> RestoredOn(string stationRoot)
    {
        try { return File.Exists(RestoredPath(stationRoot)) ? File.ReadAllLines(RestoredPath(stationRoot)).ToList() : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    public static bool NeedsRestore(string stationRoot, KitManifest? kit) => ShopKit.NeedsRestore(kit, RestoredOn(stationRoot), Here());

    /// <summary>Drives the kit can go to: USB sticks and disks that are ready. Never the Windows drive: a format wipes it.</summary>
    public static IReadOnlyList<KitTarget> Targets()
    {
        string sys = (Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\").ToUpperInvariant();
        var list = new List<KitTarget>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType is not (DriveType.Removable or DriveType.Fixed)) continue;
                string root = d.RootDirectory.FullName.ToUpperInvariant();
                if (!ShopKit.IsDriveRoot(root) || root.Equals(sys, StringComparison.Ordinal)) continue;
                list.Add(new KitTarget(root, d.VolumeLabel, d.DriveType == DriveType.Removable ? "usb" : "disk", d.AvailableFreeSpace));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { }
        }
        return list;
    }

    /// <summary>What the kit will take: the station folders, the tool, and room for the export of every driver.</summary>
    public static long Need(string stationRoot)
    {
        long sum = ShopKit.Folders.Sum(f => Size(Path.Combine(stationRoot, f)));
        if (Environment.ProcessPath is { } exe && File.Exists(exe)) sum += new FileInfo(exe).Length;
        return sum + ShopKit.DriversEstimate(DriverBackupStore.List(stationRoot).Select(b => b.Bytes));
    }

    private static long Size(string dir)
    {
        if (!Directory.Exists(dir)) return 0;
        long sum = 0;
        foreach (var f in Walk(dir)) { try { sum += new FileInfo(f).Length; } catch (IOException) { } }
        return sum;
    }

    /// <summary>Every file under <paramref name="dir"/>; links and junctions are not followed, unreadable folders are skipped.</summary>
    private static IEnumerable<string> Walk(string dir) =>
        Directory.EnumerateFiles(dir, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        });

    /// <summary>Installed programs, as "Apps" in Settings lists them (no system parts, no updates).</summary>
    public static IReadOnlyList<InstalledApp> Apps()
    {
        var list = new List<InstalledApp>();
        void Scan(RegistryHive hive, RegistryView view)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var un = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (un is null) return;
                foreach (var n in un.GetSubKeyNames())
                {
                    using var k = un.OpenSubKey(n);
                    if (k?.GetValue("DisplayName") is not string name || string.IsNullOrWhiteSpace(name)) continue;
                    if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;
                    if (k.GetValue("ParentKeyName") is string) continue;
                    if (k.GetValue("ReleaseType") is string rt && (rt.Contains("Update", StringComparison.OrdinalIgnoreCase) || rt.Equals("Hotfix", StringComparison.OrdinalIgnoreCase))) continue;
                    list.Add(new InstalledApp(name.Trim(), (k.GetValue("DisplayVersion") as string ?? string.Empty).Trim(), (k.GetValue("Publisher") as string ?? string.Empty).Trim()));
                }
            }
            catch (Exception e) when (e is SecurityException or IOException or UnauthorizedAccessException) { }
        }
        Scan(RegistryHive.LocalMachine, RegistryView.Registry64);
        Scan(RegistryHive.LocalMachine, RegistryView.Registry32);
        Scan(RegistryHive.CurrentUser, RegistryView.Default);
        return ShopKit.Sort(list);
    }

    private static string WindowsName()
    {
        int build = Environment.OSVersion.Version.Build;
        string display = string.Empty;
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var k = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            display = k?.GetValue("DisplayVersion") as string ?? string.Empty;
        }
        catch (Exception e) when (e is SecurityException or IOException or UnauthorizedAccessException) { }
        return (build >= 22000 ? "Windows 11" : "Windows 10") + (display.Length > 0 ? " " + display : string.Empty)
            + " (build " + build.ToString(CultureInfo.InvariantCulture) + ")";
    }

    private static string AppVersion() => Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? string.Empty;

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
    private static string Gb(long b) => (b / 1073741824.0).ToString("0.0", CultureInfo.InvariantCulture) + " GB";

    /// <summary>
    /// A virus on this PC would travel on the USB drive to the next one: nothing is written there until Defender says
    /// this PC is clean. Says why and what to do when it is not.
    /// </summary>
    internal static async Task<bool> CleanAsync(string what, string why, IJobLog log, CancellationToken ct)
    {
        var infected = await Task.Run(DefenderReader.ActiveInfections, ct).ConfigureAwait(false);
        if (infected.Count == 0) return true;
        log.Write(LogKind.Bad, "ما رح اعمل " + what + ": في فيروس حقيقي لسّا على هالكمبيوتر، " + why);
        foreach (var t in infected)
        {
            log.Write(LogKind.Bad, "  " + t.Latest.Name + "  (" + t.Latest.Status + ")" + (t.Latest.Active ? "  · Defender بيعتبره نشط" : string.Empty));
            foreach (var f in t.Unresolved.Take(10)) log.Write(LogKind.Warn, "    لسّا موجود وما انتظّف: " + f);
        }
        log.Write(LogKind.Note, "نضّف الكمبيوتر أول: «أمان ويندوز ← خيارات الفحص ← Microsoft Defender Offline»، بعدين فحص كامل. وبعدها جرّب " + what + " من جديد");
        return false;
    }

    // ---------- on the old PC ----------

    public static async Task<JobResult> CreateAsync(string stationRoot, string driveRoot, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        var target = ShopKit.IsDriveRoot(driveRoot) ? Targets().FirstOrDefault(t => t.Root.Equals(driveRoot, StringComparison.OrdinalIgnoreCase)) : null;
        if (target is null) { log.Write(LogKind.Bad, "القرص مش موجود أو مش جاهز: وصّل الفلاشة وحدّث القائمة"); return JobResult.Done(false); }
        log.Write(LogKind.Head, "حقيبة نقل المحل ← " + target.Root);

        if (!await CleanAsync("الحقيبة", "وممكن ينتقل مع الأدوات للكمبيوتر الجديد", log, ct).ConfigureAwait(false)) return JobResult.Done(false);

        // 1. drivers that came with the flash tools on this PC go into the vault first, so they travel with it
        log.Write(LogKind.Head, "١. تعاريف الجوالات يلي على هالكمبيوتر ← خزنة اليمان");
        int before = VaultStore.Read(stationRoot).Packages.Count;
        var index = await PcInfIndex.GetAsync(stationRoot, [], ct, rebuild: true).ConfigureAwait(false);
        var keys = AutoHeal.Keys(ModeDrivers.All.Select(m => m.HardwareId));
        var folders = PcInfIndex.Find(index, keys).Select(Path.GetDirectoryName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var folder in folders)
        {
            ct.ThrowIfCancellationRequested();
            try { await Task.Run(() => VaultStore.Learn(stationRoot, folder, log, ct), ct).ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write(LogKind.Info, "  ما قدرت آخذ " + folder + ": " + e.Message); }
        }
        int vault = VaultStore.Read(stationRoot).Packages.Count;
        log.Write(LogKind.Ok, "الخزنة: " + N(vault) + " حزمة" + (vault > before ? " (انضاف " + N(vault - before) + " من الكمبيوتر)" : string.Empty));

        // 2. room on the drive (asked again now: the drive may have filled since the list was shown)
        long need = await Task.Run(() => Need(stationRoot), ct).ConfigureAwait(false);
        long free = new DriveInfo(target.Root).AvailableFreeSpace;
        if (!ShopKit.Fits(free, need))
        {
            log.Write(LogKind.Bad, "المساحة ما بتكفي: بدها حوالي " + Gb(need + ShopKit.Margin) + " والفاضي " + Gb(free));
            return JobResult.Done(false);
        }

        DateTime now = DateTime.Now;
        string kit = Path.Combine(target.Root, ShopKit.FolderName(Environment.MachineName, now));
        for (int n = 2; Directory.Exists(kit) && n < 10; n++) kit = Path.Combine(target.Root, ShopKit.FolderName(Environment.MachineName, now) + "_" + N(n));
        if (Directory.Exists(kit)) { log.Write(LogKind.Bad, "في حقائب كثير بنفس الدقيقة: جرّب بعد دقيقة"); return JobResult.Done(false); }
        Directory.CreateDirectory(kit);
        var links = new List<JobLink> { new("folder", kit, "افتح مجلد الحقيبة") };

        // 3. the tool itself
        log.Write(LogKind.Head, "٢. البرنامج والخزنة والأدوات");
        int failed = 0;
        if (Environment.ProcessPath is { } exe && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(exe))
        {
            File.Copy(exe, Path.Combine(kit, Path.GetFileName(exe)), overwrite: false);
            log.Write(LogKind.Ok, "  " + Path.GetFileName(exe));
        }
        else { log.Write(LogKind.Warn, "  ما لقيت ملف البرنامج: انسخ ALYMAN.exe للحقيبة بإيدك"); failed++; }

        // 4. the station folders: vault, Drivers, Tools, reports
        foreach (var f in ShopKit.Folders)
        {
            string from = Path.Combine(stationRoot, f);
            if (!Directory.Exists(from)) continue;
            var (files, bad) = await Task.Run(() => CopyTree(from, Path.Combine(kit, f), ct), ct).ConfigureAwait(false);
            failed += bad;
            log.Write(bad == 0 ? LogKind.Ok : LogKind.Warn, "  " + f + ": " + N(files) + " ملف" + (bad > 0 ? " · ما انقرأ " + N(bad) : string.Empty));
        }

        // 5. every driver of this PC
        log.Write(LogKind.Head, "٣. نسخة من كل تعاريف هالكمبيوتر");
        string backup = DriverBackup.NewName(Environment.MachineName, now);
        var (infs, _) = await DriverBackupStore.ExportAsync(Path.Combine(DriverBackupStore.Root(kit), backup), log, ct).ConfigureAwait(false);
        if (infs == 0) { backup = string.Empty; failed++; }

        // 6. the programs to install again, and what is where
        log.Write(LogKind.Head, "٤. قائمة البرامج المنصّبة");
        var apps = await Task.Run(Apps, ct).ConfigureAwait(false);
        var manifest = new KitManifest(1, Environment.MachineName, Here(), WindowsName(), now, AppVersion(), backup, vault, apps);
        await File.WriteAllTextAsync(Path.Combine(kit, ShopKit.ManifestName), JsonSerializer.Serialize(manifest, Json), Utf8Bom, ct).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(kit, ShopKit.AppsName), ShopKit.AppsText(manifest), Utf8Bom, ct).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(kit, ShopKit.ReadmeName), ShopKit.Readme(manifest), Utf8Bom, ct).ConfigureAwait(false);
        int tools = apps.Count(a => a.ShopTool);
        log.Write(LogKind.Ok, N(apps.Count) + " برنامج، منها " + N(tools) + " أداة محل (أولها بالملف " + ShopKit.AppsName + ")");

        log.Write(failed == 0 ? LogKind.Ok : LogKind.Warn, "الحقيبة جاهزة: " + kit + "  ·  " + Gb(Size(kit)));
        log.Write(LogKind.Note, "على الكمبيوتر الجديد أو بعد الفورمات: شغّل ALYMAN.exe من الحقيبة واكبس «ركّب المحل». التفاصيل بملف " + ShopKit.ReadmeName);
        return new JobResult(failed == 0, false, links);
    }

    /// <summary>Copies a folder; a file that cannot be read is counted, not fatal (a tool may hold it open).</summary>
    private static (int Files, int Failed) CopyTree(string from, string to, CancellationToken ct)
    {
        int files = 0, failed = 0;
        Directory.CreateDirectory(to);
        foreach (var f in Walk(from))
        {
            ct.ThrowIfCancellationRequested();
            string dest = Path.Combine(to, Path.GetRelativePath(from, f));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(f, dest, overwrite: false);
                files++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed++;
                AppLog.Info("الحقيبة: ما انسخ " + f + ": " + e.Message);
            }
        }
        return (files, failed);
    }

    // ---------- on the new PC ----------

    public static async Task<JobResult> RestoreAsync(string stationRoot, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (Read(stationRoot) is not { } kit) { log.Write(LogKind.Bad, "هالنسخة مش من حقيبة نقل (ما في " + ShopKit.ManifestName + ")"); return JobResult.Done(false); }
        log.Write(LogKind.Head, "تركيب المحل على هالكمبيوتر · الحقيبة من " + kit.Machine + " (" + kit.Created.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ")");
        bool restart = false;

        log.Write(LogKind.Head, "١. تعاريف الكمبيوتر القديم");
        if (DriverBackup.IsValidName(kit.DriverBackup) && Directory.Exists(Path.Combine(DriverBackupStore.Root(stationRoot), kit.DriverBackup)))
        {
            log.Write(LogKind.Note, "كل تعريف بينضاف للنظام، وبيشتغل بس على الجهاز يلي إله. ممكن ياخد كم دقيقة");
            var r = await DriverBackupStore.RestoreAsync(stationRoot, kit.DriverBackup, log, ct).ConfigureAwait(false);
            restart |= r.RestartNeeded;
        }
        else log.Write(LogKind.Info, "ما في نسخة تعاريف بالحقيبة");

        log.Write(LogKind.Head, "٢. خزنة اليمان");
        var verify = await VaultStore.VerifyAsync(stationRoot, log, ct).ConfigureAwait(false);

        log.Write(LogKind.Head, "٣. تعاريف كل أوضاع الجوال");
        var modes = await ModeDriverStore.PrepareAsync(stationRoot, null, log, ct).ConfigureAwait(false);
        restart |= modes.RestartNeeded;

        log.Write(LogKind.Head, "٤. أدوات المحل");
        var here = await Task.Run(Apps, ct).ConfigureAwait(false);
        var missing = kit.Apps.Where(a => a.ShopTool && !here.Any(h => h.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase))).ToList();
        if (missing.Count == 0) log.Write(LogKind.Ok, "كل أدوات المحل منصّبة");
        else
        {
            log.Write(LogKind.Warn, "لسا ما انصّبت " + N(missing.Count) + " أداة:");
            foreach (var a in missing.Take(60)) log.Write(LogKind.Info, "  " + a.Name + (a.Version.Length > 0 ? "  " + a.Version : string.Empty));
            log.Write(LogKind.Note, "القائمة كاملة بملف " + ShopKit.AppsName + " بمجلد البرنامج");
        }

        try { await File.AppendAllTextAsync(RestoredPath(stationRoot), Here() + Environment.NewLine, ct).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write(LogKind.Info, "ما قدرت سجّل إنو المحل تركّب: " + e.Message); }

        log.Write(verify.Ok ? LogKind.Ok : LogKind.Warn, "المحل تركّب على " + Environment.MachineName);
        if (restart) log.Write(LogKind.Note, "أعد تشغيل الكمبيوتر لإكمال التعاريف");
        return new JobResult(verify.Ok, restart, [new JobLink("folder", stationRoot, "افتح مجلد البرنامج")]);
    }
}
