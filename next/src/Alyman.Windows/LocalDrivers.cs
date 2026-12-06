using Alyman.Core;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>An INF on this PC that names the device, and where it came from.</summary>
/// <param name="Signature">Null for a file from the plain Drivers folder (not vetted through the vault).</param>
public sealed record LocalInf(string Path, string Label, VaultSignature? Signature);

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

    /// <summary>A note when an unsigned package is about to be tried on a PC that will refuse it.</summary>
    public static void WarnIfUnsigned(IEnumerable<LocalInf> infs, IJobLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (!infs.Any(i => i.Signature == VaultSignature.NotSigned)) return;
        if (WindowsReadiness.Read().TestSigning is true) return;
        log.Write(LogKind.Note, "  تعريف غير موقّع: ويندوز 64 بت بيرفضه إلا بوضع الاختبار. شوف «جاهزية ويندوز للتفليش» بصفحة الكمبيوتر");
    }
}
