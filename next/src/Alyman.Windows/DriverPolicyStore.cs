using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Runtime.InteropServices;
using Alyman.Core;
using Alyman.Core.Devices;
using Alyman.Core.Drivers;
using Microsoft.Win32;

namespace Alyman.Windows;

/// <summary>How the policy stands on this Windows now.</summary>
/// <param name="Began">When Windows began to evaluate (UTC); null when it does not say.</param>
/// <param name="List">What it accepts: from this Windows' own policy file when it has one.</param>
/// <param name="ListAt">When that file came (UTC).</param>
public sealed record PolicyLook(PolicyMode Mode, DateTime? Began, DriverAllowList List, DateTime? ListAt);

/// <summary>One whole look: the policy, what is remembered of it, and every driver judged.</summary>
public sealed record PolicyReport(PolicyLook Look, PolicyMemory Memory, IReadOnlyList<PolicyDriver> Drivers);

/// <summary>
/// Reads where this Windows stands with Microsoft's driver policy, what it wrote down about old drivers, and judges
/// every maker's driver on this PC by the same list Windows uses. The policy itself is only ever read: nothing here
/// changes, removes or delays it. The rules are in <see cref="DriverPolicy"/>.
/// </summary>
public static class DriverPolicyStore
{
    private const long MostBytes = 96L * 1024 * 1024;
    private static string WinDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static string Policies => Path.Combine(Environment.SystemDirectory, "CodeIntegrity", "CiPolicies");
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    public static string FilePath(string stationRoot) => Path.Combine(stationRoot, "Drivers", DriverPolicy.FileName);

    private static readonly ShopFile<PolicyMemory> Kept = new("إنذار سياسة ويندوز", FilePath, DriverPolicy.IsGood, DriverPolicy.Parse, DriverPolicy.Serialize);

    public static PolicyMemory Memory(string stationRoot) => Kept.Read(stationRoot);

    /// <summary>Saves what the technician was told. A disk that does not let it be saved only means it is said again.</summary>
    public static void Keep(string stationRoot, PolicyMemory memory)
    {
        try { Kept.Write(stationRoot, memory); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Warn("إنذار سياسة ويندوز: ما قدرت احفظ الملف: " + e.Message); }
    }

    public static int Build()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            return int.TryParse(k?.GetValue("CurrentBuildNumber") as string, NumberStyles.None, CultureInfo.InvariantCulture, out int b) ? b : Environment.OSVersion.Version.Build;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return Environment.OSVersion.Version.Build; }
    }

    /// <summary>The moment this Windows was installed: another number after a format or a big upgrade.</summary>
    private static string Installation()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            return Convert.ToString(k?.GetValue("InstallDate"), CultureInfo.InvariantCulture) ?? string.Empty;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return string.Empty; }
    }

    // ---------- the policy ----------

    public static async Task<PolicyLook> LookAsync(CancellationToken ct)
    {
        int build = Build();
        if (build < DriverPolicy.FirstBuild) return new PolicyLook(PolicyMode.NotHere, null, DriverAllowList.Shipped, null);
        IReadOnlyList<string>? active = null;
        string tool = Path.Combine(Environment.SystemDirectory, "CiTool.exe");
        if (File.Exists(tool))
        {
            var r = await ProcessRunner.RunAsync(tool, ["-lp", "-json"], TimeSpan.FromSeconds(30), System.Text.Encoding.UTF8, ct).ConfigureAwait(false);
            string text = string.Join('\n', r.Lines);
            int from = text.IndexOf('{', StringComparison.Ordinal);
            if (from >= 0) active = DriverPolicy.ActivePolicies(text[from..]);
        }
        // Windows' own tool did not answer: the files it uses say it as well
        active ??= new[] { DriverPolicy.EnforceId, DriverPolicy.AuditId }.Where(id => File.Exists(PolicyFile("Active", id))).ToList();
        var mode = DriverPolicy.Mode(build, active);
        var (list, at) = await Task.Run(() => OwnList(mode), ct).ConfigureAwait(false);
        return new PolicyLook(mode, mode == PolicyMode.Evaluation ? Began() : null, list, at);
    }

    private static string PolicyFile(string folder, string id) => Path.Combine(Policies, folder, "{" + id.ToUpperInvariant() + "}.cip");

    private static (DriverAllowList List, DateTime? At) OwnList(PolicyMode mode)
    {
        string[] ids = mode == PolicyMode.Enforced ? [DriverPolicy.EnforceId, DriverPolicy.AuditId] : [DriverPolicy.AuditId, DriverPolicy.EnforceId];
        foreach (var folder in new[] { "Active", "Reserved" })
            foreach (var id in ids)
            {
                string file = PolicyFile(folder, id);
                try
                {
                    if (!File.Exists(file)) continue;
                    var list = DriverAllowList.From(CodePolicyFile.Read(File.ReadAllBytes(file)));
                    if (list.Certificates + list.Files > 0) return (list, File.GetLastWriteTimeUtc(file));
                }
                catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException) { AppLog.Warn("إنذار سياسة ويندوز: ما انقرأت لائحة ويندوز (" + Path.GetFileName(file) + "): " + e.Message); }
            }
        return (DriverAllowList.Shipped, null);
    }

    private const string EvaluationKey = @"SYSTEM\CurrentControlSet\Control\CI\WhqlOnlyEvaluation";

    private static DateTime? Began()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(EvaluationKey);
            if (k?.GetValue("CalendarTimestamp") is not long t || t <= 0) return null;
            var at = DateTime.FromFileTimeUtc(t);
            return at.Year >= 2026 && at <= DateTime.UtcNow.AddDays(1) ? at : null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException) { return null; }
    }

    /// <summary>All Windows keeps about its evaluation, as it is (for the self-test: Microsoft explains only one of the values).</summary>
    public static string EvaluationValues()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(EvaluationKey);
            return k is null ? string.Empty : string.Join(" · ", k.GetValueNames().Select(n => n + "=" + (k.GetValue(n) is byte[] b ? Convert.ToHexString(b) : Convert.ToString(k.GetValue(n), CultureInfo.InvariantCulture))));
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return string.Empty; }
    }

    public static string Query => "*[System[(EventID=3076 or EventID=3077)]]";

    /// <summary>What Windows wrote about drivers that break the policy, newest first.</summary>
    public static IReadOnlyList<PolicyEvent> Events()
    {
        var found = new List<PolicyEvent>();
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(DriverPolicy.LogName, PathType.LogName, Query) { ReverseDirection = true });
            for (int i = 0; i < 2000; i++)
            {
                using var e = reader.ReadEvent();
                if (e is null) break;
                if (DriverPolicy.Event(e.ToXml()) is { } p) found.Add(p);
            }
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException or InvalidOperationException) { AppLog.Warn("إنذار سياسة ويندوز: ما انقرأ سجل ويندوز: " + e.Message); }
        return found;
    }

    /// <summary>Windows stopped this driver file because of the policy, not for another reason.</summary>
    public static bool Stopped(string sysFile) =>
        sysFile.Length > 0 && Build() >= DriverPolicy.FirstBuild && Events().Any(e => e.Stopped && e.File.Equals(sysFile, StringComparison.OrdinalIgnoreCase));

    // ---------- the drivers ----------

    /// <summary>
    /// The folder in the driver store Windows keeps for oemNN.inf; null when it has none. Asked from Windows itself: its
    /// registry shows only the drivers it needs to start, the others are in a part it opens for itself alone.
    /// </summary>
    internal static string? PackageFolder(string published)
    {
        var path = new char[1024];
        return Native.SetupGetInfDriverStoreLocationW(Path.Combine(WinDir, "INF", published), IntPtr.Zero, null, path, path.Length, out _)
            && Path.GetDirectoryName(new string(path, 0, Math.Max(0, Array.IndexOf(path, '\0')))) is { Length: > 0 } folder && Directory.Exists(folder) ? folder : null;
    }

    private static class Native
    {
        [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetupGetInfDriverStoreLocationW(string file, IntPtr platform, string? locale, [Out] char[] buffer, int size, out int required);
    }

    private static CodeSignature? Catalog(string published, string infText, string? folder)
    {
        var cats = DriverCatalog.InfCatalogs(infText);
        var files = cats.Where(_ => folder is not null).Select(c => Path.Combine(folder!, c))
            .Append(Path.Combine(WinDir, "INF", Path.ChangeExtension(published, ".cat")));      // the store's own copy beside the INF
        foreach (var file in files.Where(File.Exists))
        {
            if (CatalogSignature.SignerSubject(file) is not { } signer) return null;            // there, but it does not hold
            try { return SignedImage.ReadCatalog(File.ReadAllBytes(file)) ?? new CodeSignature(signer, []); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new CodeSignature(signer, []); }
        }
        return null;
    }

    private static readonly ushort Here = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? SignedImage.Arm64 : SignedImage.Amd64;

    private static SignedImage? Image(string file)
    {
        try { return new FileInfo(file) is { Exists: true, Length: < MostBytes } ? SignedImage.Read(File.ReadAllBytes(file)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A kernel file of a package, for this kind of processor. A package may bring one for each Windows it knows.</summary>
    private static List<SignedImage> Images(string? folder, string leaf)
    {
        if (folder is null) return [];
        try { return Directory.EnumerateFiles(folder, leaf, SearchOption.AllDirectories).Take(24).Select(Image).OfType<SignedImage>().Where(i => i.Machine == Here).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
    }

    private static List<PolicyDriver> Packages(IReadOnlyList<string> pnputil, DriverAllowList list, CancellationToken ct)
    {
        var rows = new List<PolicyDriver>();
        foreach (var p in PnpUtil.ParseEnumDrivers(pnputil))
        {
            ct.ThrowIfCancellationRequested();
            string text;
            try { text = File.ReadAllText(Path.Combine(WinDir, "INF", p.Published)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            var inf = DriverCleaner.ParseInf(text);
            bool phone = DriverCleaner.IsPhoneClass(inf.ClassGuid);
            var files = inf.ServiceBinaries.Select(DriverPolicy.Leaf).Where(f => f.EndsWith(".sys", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var own = files.Where(f => !DriverPolicy.IsWindowsFile(f)).ToList();
            if (own.Count == 0 && !phone) continue;                                              // a printer, a screen: nothing in the kernel
            string? folder = PackageFolder(p.Published);
            var catalog = Catalog(p.Published, text, folder);
            var fates = new List<DriverFate>();
            var hashes = new List<string>();
            if (own.Count > 0 && DriverPolicy.IsMicrosofts(catalog?.Signer)) fates.Add(DriverFate.Microsoft);      // no need to open its files
            else
                foreach (var leaf in own)
                {
                    var images = Images(folder, leaf);
                    hashes.AddRange(images.SelectMany(i => i.Hashes));
                    fates.AddRange(images.Count == 0 ? [DriverPolicy.Judge(catalog, null, list)] : images.Select(i => DriverPolicy.Judge(catalog, i, list)));
                }
            rows.Add(new PolicyDriver(p.Published, p.Provider, p.Version, DriverCleaner.PhoneClasses.GetValueOrDefault(inf.ClassGuid, p.ClassName), phone, files,
                DriverPolicy.CommonName(catalog?.Signer), DriverPolicy.Worst(fates), inf.HardwareIds, hashes.Distinct().ToList()));
        }
        return rows;
    }

    /// <summary>
    /// Kernel drivers a program put in by itself (a dongle, a USB filter), which are in no package. Signed by Microsoft,
    /// inside or by an installed catalog: Windows' own, or a package's file at its old place, and passed over.
    /// </summary>
    private static List<PolicyDriver> Loose(DriverAllowList list, HashSet<string> known, CancellationToken ct)
    {
        var rows = new List<PolicyDriver>();
        string repo = Path.Combine(Environment.SystemDirectory, "DriverStore");
        using var installed = new InstalledCatalogs();
        using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        foreach (var name in services?.GetSubKeyNames() ?? [])
        {
            ct.ThrowIfCancellationRequested();
            string? file;
            try
            {
                using var s = services!.OpenSubKey(name);
                if (s?.GetValue("Type") is not (1 or 2)) continue;                               // kernel, file system
                string path = s.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? string.Empty;
                file = DriverPolicy.ServicePath(path, WinDir);
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { continue; }
            if (file is null || file.StartsWith(repo, StringComparison.OrdinalIgnoreCase) || Image(file) is not { Signatures.Count: > 0 } image) continue;
            if (image.Machine != Here || known.Overlaps(image.Hashes) || image.Signatures.Any(s => DriverPolicy.IsMicrosofts(s.Signer))) continue;
            var signers = installed.Of(image);
            if (signers.Any(s => DriverPolicy.IsMicrosofts(s.Signer))) continue;
            string maker = DriverPolicy.CommonName(image.Signatures[0].Signer);
            var fate = signers.Select(s => DriverPolicy.Judge(s, image, list)).Append(DriverPolicy.Judge(null, image, list)).Min();       // one signature that is accepted is enough
            rows.Add(new PolicyDriver(name, maker, string.Empty, "برنامج", false, [Path.GetFileName(file)], maker, fate, [], image.Hashes) { Loose = true });
        }
        return rows;
    }

    /// <summary>Every maker's driver on this PC with kernel code of its own (and the phones' drivers without), judged. Read-only.</summary>
    public static async Task<IReadOnlyList<PolicyDriver>> ScanAsync(PolicyLook look, PolicyMemory memory, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(look);
        ArgumentNullException.ThrowIfNull(memory);
        var r = await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), ["/enum-drivers"], TimeSpan.FromMinutes(2), ProcessRunner.Oem, ct).ConfigureAwait(false);
        if (!r.Ok) throw new InvalidOperationException("تعذّرت قراءة مخزن التعاريف (pnputil)");
        return await Task.Run(() =>
        {
            var all = Packages(r.Lines, look.List, ct);
            all.AddRange(Loose(look.List, all.SelectMany(d => d.Hashes).ToHashSet(StringComparer.OrdinalIgnoreCase), ct));
            var judged = DriverPolicy.WithPassing(all.Select(d => DriverPolicy.WithRecord(d, memory.Seen, look.ListAt)).ToList(), memory.Seen, look.List, DateTime.UtcNow);
            return DriverPolicy.WithReplacements(judged)
                .OrderByDescending(d => d.Fate).ThenByDescending(d => d.Phone).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }, ct).ConfigureAwait(false);
    }

    /// <summary>A whole look, and what is new in it is remembered.</summary>
    public static async Task<PolicyReport> ReportAsync(string stationRoot, CancellationToken ct)
    {
        var look = await LookAsync(ct).ConfigureAwait(false);
        var memory = Kept.Read(stationRoot);
        if (look.Mode != PolicyMode.NotHere)
        {
            var events = await Task.Run(Events, ct).ConfigureAwait(false);
            try { memory = Kept.Change(stationRoot, m => DriverPolicy.Learn(m, look.Mode, events, DateTime.UtcNow, Installation())); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("إنذار سياسة ويندوز: ما قدرت احفظ الملف: " + e.Message);
                memory = DriverPolicy.Learn(memory, look.Mode, events, DateTime.UtcNow, Installation());
            }
        }
        return new PolicyReport(look, memory, await ScanAsync(look, memory, ct).ConfigureAwait(false));
    }

    // ---------- replacements ----------

    private const int MostModes = 4;

    /// <summary>
    /// For each phone driver that stops: puts a driver signed by Microsoft for the same phone modes in Windows, beside the
    /// old one. The old one stays: a flashing tool may ask for it, and Windows says itself when it no longer takes it.
    /// </summary>
    public static async Task<JobResult> PrepareAsync(string stationRoot, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        log.Write(LogKind.Head, "بدائل موقّعة للتعاريف القديمة");
        log.Write(LogKind.Progress, "قراءة التعاريف…");
        var report = await ReportAsync(stationRoot, ct).ConfigureAwait(false);
        List<PolicyDriver> Open(IReadOnlyList<PolicyDriver> all) => all.Where(d => d.Risk && d.Missing.Count > 0).ToList();
        var open = Open(report.Drivers);
        int risk = report.Drivers.Count(d => d.Risk);
        if (risk == 0) { log.Write(LogKind.Ok, "ما في ولا تعريف رح يوقف: ما في شي ناقص"); return JobResult.Done(true); }
        foreach (var d in report.Drivers.Where(d => d.Risk && d.Missing.Count == 0))
            log.Write(d.Replacement.Length > 0 ? LogKind.Ok : LogKind.Info, d.Replacement.Length > 0 ? "بديله جاهز: " + d.Name + " ← " + d.Replacement
                : "مو تعريف جوال: " + d.Name + " (" + string.Join(", ", d.Files) + "). بديله نسخة أحدث من موقع الشركة أو البرنامج يلي جابه");

        var drivers = report.Drivers;
        var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int added = 0;
        bool offline = false;
        foreach (var old in open)
        {
            if (offline) break;
            log.Write(LogKind.Head, "[ " + old.Name + " · " + string.Join(", ", old.Files) + " ]");
            // the modes a phone is flashed in come first
            foreach (var id in old.Missing.OrderByDescending(i => PhoneModes.Identify(i)?.Service == true).Take(MostModes))
            {
                ct.ThrowIfCancellationRequested();
                if (!tried.Add(id) || drivers.FirstOrDefault(d => d.Published == old.Published) is { } now && !now.Missing.Contains(id)) continue;
                string who = PhoneModes.Identify(id)?.Label ?? UsbIds.Default.Describe(id) ?? id;
                var (got, source) = await ModeDriverStore.AddSignedAsync(stationRoot, id, log, ct).ConfigureAwait(false);
                if (got == WebOutcome.Offline) { offline = true; log.Write(LogKind.Warn, "ما في إنترنت: وصّل الكمبيوتر وعيد"); break; }
                if (got != WebOutcome.Fixed) { log.Write(LogKind.Info, "  " + who + ": ما في تعريف موقّع من مايكروسوفت بالمصادر الرسمية"); continue; }
                added++;
                log.Write(LogKind.Ok, "  " + who + ": انضاف (" + source + ")");
                drivers = await ScanAsync(report.Look, report.Memory, ct).ConfigureAwait(false);
            }
        }
        var left = Open(drivers);
        log.Write(left.Count == 0 ? LogKind.Ok : LogKind.Warn, "انضاف " + N(added) + " · " + (left.Count == 0 ? "كل تعريف جوال قديم صار إله بديل" : "لسا بلا بديل كامل: " + string.Join("، ", left.Select(d => d.Name).Distinct())));
        if (left.Count > 0 && !offline)
            log.Write(LogKind.Note, "هدول ما نزّلت مايكروسوفت ولا الشركة نسخة موقّعة إلهن لهلّق. الشغل عليهن بيضل ماشي لحد ما تتفعّل السياسة، وبعدها على كمبيوتر ويندوز 10، أو لما تطلع نسخة موقّعة: عيد هالزر كل فترة");
        log.Write(LogKind.Note, "التعاريف القديمة ضلّت مكانها: ما انحذف شي وما تغيّرت أي حماية بويندوز");
        return new JobResult(left.Count == 0, false, []);
    }
}
