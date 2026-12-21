using Alyman.Core.Drivers;

namespace Alyman.Windows;

/// <summary>
/// Reads every phone driver package in the driver store and how it is signed (see <see cref="LegacyDrivers"/>).
/// Read-only: nothing is installed, removed or changed.
/// </summary>
public static class LegacyDriverScan
{
    private static string WinDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    /// <summary>The package folder(s) Windows keeps for oemNN.inf (DriverDatabase\DriverInfFiles), newest last.</summary>
    private static List<string> PackageFolders(string published)
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\DriverDatabase\DriverInfFiles\" + published);
            return k?.GetValue(string.Empty) is string[] ids ? ids.Where(i => i.Length > 0 && i.IndexOfAny(['\\', '/']) < 0).ToList() : [];
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return []; }
    }

    private static string? Signer(string published, string infText)
    {
        string repo = Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository");
        var cats = DriverCatalog.InfCatalogs(infText);
        foreach (var folder in Enumerable.Reverse(PackageFolders(published)))
            foreach (var cat in cats)
            {
                string path = Path.Combine(repo, folder, cat);
                if (File.Exists(path)) return CatalogSignature.SignerSubject(path);
            }
        // the store's own copy of the catalog sits beside the INF as oemNN.cat
        string beside = Path.Combine(WinDir, "INF", Path.ChangeExtension(published, ".cat"));
        return File.Exists(beside) ? CatalogSignature.SignerSubject(beside) : null;
    }

    public static async Task<IReadOnlyList<LegacyDriver>> ScanAsync(CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), ["/enum-drivers"], TimeSpan.FromMinutes(2), ProcessRunner.Oem, ct).ConfigureAwait(false);
        if (!r.Ok) throw new InvalidOperationException("تعذّرت قراءة مخزن التعاريف (pnputil)");
        return await Task.Run(() =>
        {
            var all = new List<(LegacyDriver Driver, IReadOnlyList<string> Ids)>();
            foreach (var p in PnpUtil.ParseEnumDrivers(r.Lines))
            {
                ct.ThrowIfCancellationRequested();
                string text;
                try { text = File.ReadAllText(Path.Combine(WinDir, "INF", p.Published)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                var inf = DriverCleaner.ParseInf(text);
                if (!DriverCleaner.IsPhoneClass(inf.ClassGuid)) continue;
                string? signer = Signer(p.Published, text);
                var files = inf.ServiceBinaries.Select(LegacyDrivers.Leaf).Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var trust = LegacyDrivers.Judge(signer, inf.ServiceBinaries);
                string cls = DriverCleaner.PhoneClasses.GetValueOrDefault(inf.ClassGuid, p.ClassName);
                all.Add((new LegacyDriver(p.Published, p.Provider, p.Version, cls, files, trust, LegacyDrivers.CommonName(signer),
                    inf.HardwareIds.Count > 0 ? inf.HardwareIds[0] : string.Empty, string.Empty), inf.HardwareIds));
            }
            var modern = all.Where(a => a.Driver.Trust == DriverTrust.Microsoft).Select(a => (a.Driver.Published, a.Driver.Provider, a.Driver.Version, a.Ids)).ToList();
            return (IReadOnlyList<LegacyDriver>)all.Select(a => a.Driver.Trust is DriverTrust.CrossSigned or DriverTrust.NotSigned
                    ? a.Driver with { Alternative = LegacyDrivers.AlternativeFor(a.Driver, modern) } : a.Driver)
                .OrderBy(d => d.Trust switch { DriverTrust.CrossSigned => 0, DriverTrust.NotSigned => 1, DriverTrust.WindowsDriver => 2, _ => 3 })
                .ThenBy(d => d.Provider, StringComparer.OrdinalIgnoreCase).ToList();
        }, ct).ConfigureAwait(false);
    }
}
