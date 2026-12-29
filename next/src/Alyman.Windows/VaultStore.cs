using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alyman.Core;
using Alyman.Core.Drivers;

namespace Alyman.Windows;

/// <summary>A vault package as the page shows it.</summary>
public sealed record VaultView(string Name, VaultSignature Signature, int Ids, int Files, DateTime AddedAt, string Sample);

/// <summary>
/// The vault on disk: Drivers\Vault\&lt;package&gt;\… plus Drivers\Vault\vault.json. New packages are dropped as a folder
/// or a .zip into Drivers\Vault\_Inbox and imported from there (no file dialogs, no paths from the page).
/// </summary>
public static class VaultStore
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
    private const long MaxPackageBytes = 2L * 1024 * 1024 * 1024;

    public static string Root(string stationRoot) => Path.Combine(stationRoot, "Drivers", "Vault");
    public static string Inbox(string stationRoot) => Path.Combine(Root(stationRoot), Vault.InboxName);
    private static string ManifestPath(string stationRoot) => Path.Combine(Root(stationRoot), Vault.ManifestName);

    private static readonly ShopFile<VaultManifest> Manifest = new("قائمة الخزنة", ManifestPath, IsGood, Parse, m => JsonSerializer.Serialize(m, Json));

    private static bool IsGood(string json)
    {
        try { return JsonSerializer.Deserialize<VaultManifest>(json, Json)?.Packages is not null; }
        catch (JsonException) { return false; }
    }

    private static VaultManifest Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return VaultManifest.Empty;
        try
        {
            var m = JsonSerializer.Deserialize<VaultManifest>(json, Json);
            if (m?.Packages is null) return VaultManifest.Empty;
            // a hand-edited manifest: drop entries that miss a field instead of failing later
            return m with { Packages = m.Packages.Where(p => p is { Name: not null, Folder: not null, HardwareIds: not null, Files: not null }).ToList() };
        }
        catch (JsonException) { return VaultManifest.Empty; }
    }

    public static VaultManifest Read(string stationRoot) => Manifest.Read(stationRoot);

    /// <summary>Takes in the packages of an earlier copy of the list, except those that are <paramref name="sound"/> here. Throws on a disk problem.</summary>
    internal static void Join(string stationRoot, string copy, IReadOnlyCollection<string> sound) => Manifest.Change(stationRoot, here => Vault.Join(here, Parse(copy), sound));

    private static void Write(string stationRoot, VaultManifest m) => Manifest.Write(stationRoot, m);

    public static IReadOnlyList<VaultView> List(string stationRoot) =>
        Read(stationRoot).Packages.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(p => new VaultView(p.Name, p.Signature, p.HardwareIds.Count, p.Files.Count, p.AddedAt, p.HardwareIds.Count > 0 ? p.HardwareIds[0] : string.Empty)).ToList();

    /// <summary>Every file under <paramref name="dir"/> → its SHA-256 (lower-case hex), keyed by its path inside the folder with '/'.</summary>
    private static Dictionary<string, string> Hashes(string dir, CancellationToken ct)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            using var s = File.OpenRead(f);
            map[Path.GetRelativePath(dir, f).Replace('\\', '/')] = Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
        }
        return map;
    }

    /// <summary>The package's differences from when it was added; empty = intact.</summary>
    public static IReadOnlyList<string> Check(string stationRoot, VaultPackage pkg, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pkg);
        string dir = Path.Combine(Root(stationRoot), pkg.Folder);
        if (!Vault.IsValidName(pkg.Folder) || !Directory.Exists(dir)) return ["المجلد مش موجود"];
        try { return Vault.Differences(pkg, Hashes(dir, ct)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ["ما انقرت: " + e.Message]; }   // unreadable = not proven intact
    }

    /// <summary>How Windows would see the INF: Microsoft WHQL, signed by a trusted publisher, or unsigned.</summary>
    private static VaultSignature InfSignature(string inf, string text)
    {
        var cats = DriverCatalog.InfCatalogs(text);
        if (cats.Count == 0) return VaultSignature.NotSigned;
        string folder = Path.GetDirectoryName(inf)!;
        var each = cats.Select(c => Path.Combine(folder, c)).Select(c =>
            CatalogSignature.IsMicrosoftSigned(c) ? VaultSignature.Whql : CatalogSignature.IsTrusted(c) ? VaultSignature.Vendor : VaultSignature.NotSigned);
        return Vault.Weakest(each);
    }

    /// <summary>Imports everything waiting in the inbox: each folder or .zip becomes one package, hashed and checked.</summary>
    public static async Task<JobResult> ImportAsync(string stationRoot, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        string inbox = Inbox(stationRoot);
        Directory.CreateDirectory(inbox);
        var links = new[] { new JobLink("folder", inbox, "افتح مجلد الاستيراد") };
        log.Write(LogKind.Head, "استيراد تعاريف للخزنة");
        var entries = Directory.EnumerateFileSystemEntries(inbox).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (entries.Count == 0)
        {
            log.Write(LogKind.Warn, "مجلد الاستيراد فاضي");
            log.Write(LogKind.Note, "حط بمجلد الاستيراد مجلد التعريف (أو ملف zip)، كل تعريف بمجلد لحاله، وبعدين اكبس «استورد»");
            return new JobResult(false, false, links);
        }

        int added = 0, skipped = 0;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            string leaf = Path.GetFileName(entry);
            string? source = null, temp = null;
            try
            {
                if (Directory.Exists(entry)) source = entry;
                else if (leaf.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    if (ZipSize(entry) > MaxPackageBytes) { skipped++; log.Write(LogKind.Warn, leaf + ": محتواه أكبر من 2 GB: مش حزمة تعريف"); continue; }
                    temp = Path.Combine(Root(stationRoot), "_unzip_" + Guid.NewGuid().ToString("N")[..8]);
                    await Task.Run(() => ZipFile.ExtractToDirectory(entry, temp), ct).ConfigureAwait(false);   // refuses entries that escape the folder
                    source = temp;
                }
                else { skipped++; log.Write(LogKind.Warn, leaf + ": مش مجلد ولا zip. فكّ الضغط أو استخرج التعريف من البرنامج، وحطه بمجلد"); continue; }

                var result = await Task.Run(() => AddOne(stationRoot, source, Path.GetFileNameWithoutExtension(leaf), log, ct), ct).ConfigureAwait(false);
                if (result is null) { skipped++; continue; }
                added++;
                try { if (temp is null) Directory.Delete(entry, recursive: true); else File.Delete(entry); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    log.Write(LogKind.Note, leaf + ": انضاف، بس ما قدرت أشيله من مجلد الاستيراد. شيله بإيدك حتى ما ينضاف مرة تانية");
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                skipped++;
                log.Write(LogKind.Bad, leaf + ": " + e.Message);
            }
            finally
            {
                if (temp is not null && Directory.Exists(temp)) { try { Directory.Delete(temp, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
            }
        }
        log.Write(added > 0 ? LogKind.Ok : LogKind.Warn, "انضاف للخزنة " + N(added) + (skipped > 0 ? " · ما انضاف " + N(skipped) : string.Empty));
        return new JobResult(added > 0 && skipped == 0, false, links);
    }

    private const long MaxLearnBytes = 300L * 1024 * 1024;

    /// <summary>
    /// Keeps a driver folder that worked from elsewhere on the PC: skipped when the vault already has a package for the
    /// same hardware IDs, or when the folder is too big to be a driver package (it is a whole program).
    /// </summary>
    public static void Learn(string stationRoot, string folder, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (!Directory.Exists(folder)) return;
        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Take(3001).ToList();
        if (files.Count > 3000 || files.Sum(f => new FileInfo(f).Length) > MaxLearnBytes) { log.Write(LogKind.Info, "  مجلد كبير (برنامج كامل): ما انحفظ بالخزنة"); return; }
        var ids = Directory.EnumerateFiles(folder, "*.inf", SearchOption.AllDirectories)
            .SelectMany(i => DriverCleaner.ParseInf(File.ReadAllText(i)).HardwareIds).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var manifest = Read(stationRoot);
        if (ids.Count == 0 || Vault.Covering(manifest, Alyman.Core.Pc.AutoHeal.Keys(ids)).Any(p => ids.All(id => p.HardwareIds.Contains(id, StringComparer.OrdinalIgnoreCase)))) return;
        string parent = Path.GetFileName(Path.GetDirectoryName(folder)) ?? string.Empty;
        string wanted = (parent.Length > 0 ? parent + " - " : string.Empty) + Path.GetFileName(folder);
        if (AddOne(stationRoot, folder, wanted, log, ct) is { } pkg) log.Write(LogKind.Ok, "  انحفظ بخزنة اليمان تلقائياً: " + pkg.Name);
    }

    /// <summary>The unpacked size a .zip declares, read before anything is extracted.</summary>
    private static long ZipSize(string zip)
    {
        using var a = ZipFile.OpenRead(zip);
        long sum = 0;
        foreach (var e in a.Entries) sum += e.Length;
        return sum;
    }

    /// <summary>Copies one package folder into the vault, pins every file, and records what it serves.</summary>
    private static VaultPackage? AddOne(string stationRoot, string source, string wanted, IJobLog log, CancellationToken ct)
    {
        var infs = Directory.EnumerateFiles(source, "*.inf", SearchOption.AllDirectories).ToList();
        if (infs.Count == 0) { log.Write(LogKind.Warn, wanted + ": ما فيه ولا ملف .inf: مش تعريف (يمكن برنامج تنصيب، استخرج التعريف منه)"); return null; }
        long size = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
        if (size > MaxPackageBytes) { log.Write(LogKind.Warn, wanted + ": أكبر من 2 GB: مش حزمة تعريف"); return null; }

        var ids = new List<string>();
        var sigs = new List<VaultSignature>();
        foreach (var inf in infs)
        {
            string text = File.ReadAllText(inf);
            foreach (var id in DriverCleaner.ParseInf(text).HardwareIds) if (!ids.Contains(id, StringComparer.OrdinalIgnoreCase)) ids.Add(id);
            sigs.Add(InfSignature(inf, text));
        }
        if (ids.Count == 0) { log.Write(LogKind.Warn, wanted + ": ما لقيت فيه معرّفات أجهزة"); return null; }

        var manifest = Manifest.ReadToChange(stationRoot);
        string name = Vault.FreeName(wanted, manifest.Packages.Select(p => p.Name).Concat(Directory.Exists(Root(stationRoot))
            ? Directory.EnumerateDirectories(Root(stationRoot)).Select(Path.GetFileName).OfType<string>() : []));
        string dest = Path.Combine(Root(stationRoot), name);
        List<VaultFile> files;
        try
        {
            CopyTree(source, dest, ct);
            files = Hashes(dest, ct).Select(kv => new VaultFile(kv.Key, kv.Value)).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch
        {
            // never leave a half-copied folder behind: it is not in the manifest and would only confuse
            try { if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
        var pkg = new VaultPackage(name, name, DateTime.Now, Vault.Weakest(sigs), ids, files);
        Write(stationRoot, Vault.With(manifest, pkg));
        log.Write(LogKind.Ok, "✔ " + name + ": " + N(ids.Count) + " معرّف · " + N(files.Count) + " ملف · " + SignatureWords(pkg.Signature));
        return pkg;
    }

    private static void CopyTree(string from, string to, CancellationToken ct)
    {
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        Directory.CreateDirectory(to);
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            File.Copy(f, Path.Combine(to, Path.GetRelativePath(from, f)), overwrite: false);
        }
    }

    public static string SignatureWords(VaultSignature s) => s switch
    {
        VaultSignature.Whql => "موقّع من مايكروسوفت",
        VaultSignature.Vendor => "موقّع",
        _ => "غير موقّع (بيحتاج وضع الاختبار)",
    };

    /// <summary>Checks every package against what was pinned; the job lists each change.</summary>
    public static async Task<JobResult> VerifyAsync(string stationRoot, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        var m = Read(stationRoot);
        log.Write(LogKind.Head, "فحص سلامة الخزنة: " + N(m.Packages.Count) + " حزمة");
        int bad = 0;
        foreach (var p in m.Packages)
        {
            var diff = await Task.Run(() => Check(stationRoot, p, ct), ct).ConfigureAwait(false);
            if (diff.Count == 0) { log.Write(LogKind.Ok, "سليمة: " + p.Name); continue; }
            bad++;
            log.Write(LogKind.Bad, "تغيّرت: " + p.Name);
            foreach (var d in diff.Take(8)) log.Write(LogKind.Info, "  " + d);
        }
        if (bad > 0) log.Write(LogKind.Note, "الحزمة يلي تغيّرت ما بتنثبّت. إذا إنت غيّرتها عن قصد: احذفها من الخزنة واستوردها من جديد");
        return JobResult.Done(bad == 0);
    }

    public static JobResult Remove(string stationRoot, string name, IJobLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        var m = Manifest.ReadToChange(stationRoot);
        var pkg = m.Packages.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (pkg is null || !Vault.IsValidName(pkg.Folder)) { log.Write(LogKind.Warn, "مش موجودة بالخزنة"); return JobResult.Done(false); }
        string dir = Path.Combine(Root(stationRoot), pkg.Folder);
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write(LogKind.Bad, "ما قدرت أحذف المجلد: " + e.Message); return JobResult.Done(false); }
        Write(stationRoot, Vault.Without(m, pkg.Name));
        log.Write(LogKind.Ok, "انشالت من الخزنة: " + pkg.Name + " (التعاريف يلي انثبّتت منها بتضل بويندوز)");
        return JobResult.Done(true);
    }

    /// <summary>
    /// INF files from intact vault packages that name one of the keys. A package that changed since it was added is
    /// refused and reported; it is never installed.
    /// </summary>
    public static List<(VaultPackage Package, string Inf)> FindFor(string stationRoot, IReadOnlyList<string> keys, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        var hits = new List<(VaultPackage, string)>();
        foreach (var pkg in Vault.Covering(Read(stationRoot), keys))
        {
            var diff = Check(stationRoot, pkg, ct);
            if (diff.Count > 0) { log.Write(LogKind.Bad, "  الخزنة: «" + pkg.Name + "» تغيّرت من وقت ما انضافت، انرفضت (" + diff[0] + ")"); continue; }
            string dir = Path.Combine(Root(stationRoot), pkg.Folder);
            try
            {
                foreach (var inf in Directory.EnumerateFiles(dir, "*.inf", SearchOption.AllDirectories))
                    if (Alyman.Core.Pc.AutoHeal.InfNames(File.ReadAllText(inf), keys)) hits.Add((pkg, inf));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write(LogKind.Warn, "  الخزنة: «" + pkg.Name + "» ما انقرت: " + e.Message); }
        }
        return hits;
    }
}
