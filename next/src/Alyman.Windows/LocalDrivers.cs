using Alyman.Core;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>An INF on this PC that names the device, and where it came from.</summary>
/// <param name="Signature">Null for a file from the plain Drivers folder or elsewhere on the PC (not vetted through the vault).</param>
/// <param name="OnPc">Found in a tool's folder elsewhere on this PC; worth keeping in the vault once it works.</param>
public sealed record LocalInf(string Path, string Label, VaultSignature? Signature, bool OnPc = false);

/// <summary>Drivers the shop already has: intact vault packages first, then the rest of the Drivers folder.</summary>
public static class LocalDrivers
{
    private const long MaxInfBytes = 8 * 1024 * 1024;

    public static List<LocalInf> Find(string stationRoot, IReadOnlyList<string> keys, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var list = new List<LocalInf>();
        if (keys.Count == 0) return list;
        foreach (var (pkg, inf) in VaultStore.FindFor(stationRoot, keys, log, ct))
            list.Add(new LocalInf(inf, "الخزنة · " + pkg.Name + " · " + Path.GetFileName(inf), pkg.Signature));

        string drivers = Path.Combine(stationRoot, "Drivers");
        string vault = VaultStore.Root(stationRoot) + Path.DirectorySeparatorChar;
        if (!Directory.Exists(drivers)) return list;
        List<string> files;
        try { files = Directory.EnumerateFiles(drivers, "*.inf", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return list; }
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            if (f.StartsWith(vault, StringComparison.OrdinalIgnoreCase)) continue;   // the vault was searched (and checked) above; its inbox is not vetted yet
            try
            {
                if (new FileInfo(f).Length <= MaxInfBytes && AutoHeal.InfNames(File.ReadAllText(f), keys))
                    list.Add(new LocalInf(f, Path.GetRelativePath(drivers, f), null));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return list;
    }

    /// <summary>
    /// <see cref="Find"/>, then the drivers that came with the tools installed elsewhere on this PC
    /// (<see cref="PcInfIndex"/>), for the devices whose maker publishes nothing online.
    /// </summary>
    public static async Task<List<LocalInf>> FindAsync(string stationRoot, IReadOnlyList<string> keys, IJobLog log, CancellationToken ct)
    {
        var list = await Task.Run(() => Find(stationRoot, keys, log, ct), ct).ConfigureAwait(false);
        if (list.Count > 0 || keys.Count == 0) return list;
        var index = await PcInfIndex.GetAsync(stationRoot, keys, ct, walking: () => log.Write(LogKind.Progress, "عم دوّر على التعاريف يلي مع أدوات التفليش على هالكمبيوتر (ممكن ياخد نص دقيقة)…")).ConfigureAwait(false);
        foreach (var f in PcInfIndex.Find(index, keys).Where(File.Exists))      // a tool may have been removed since the index was made
            list.Add(new LocalInf(f, "على الكمبيوتر · " + f, null, OnPc: true));
        return list;
    }

    /// <summary>
    /// A driver found in a tool's folder just worked: its folder goes into the vault (pinned like any import), so the
    /// next PC or a reinstall finds it there. Big folders (a whole program) are left alone.
    /// </summary>
    public static void Learn(string stationRoot, IEnumerable<LocalInf> worked, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        foreach (var dir in worked.Where(i => i.OnPc).Select(i => System.IO.Path.GetDirectoryName(i.Path)!).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try { VaultStore.Learn(stationRoot, dir, log, ct); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write(LogKind.Info, "  ما انحفظ بالخزنة: " + e.Message); }
        }
    }

    /// <summary>A note when an unsigned package is about to be tried on a PC that will refuse it.</summary>
    public static void WarnIfUnsigned(IEnumerable<LocalInf> infs, IJobLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (!infs.Any(i => i.Signature == VaultSignature.NotSigned)) return;
        if (WindowsReadiness.Read().TestSigning is true) return;
        log.Write(LogKind.Note, "  تعريف غير موقّع: ويندوز 64 بت بيرفضه إلا بوضع الاختبار. شوف «جاهزية ويندوز للتفليش» بصفحة الكمبيوتر");
    }
}
