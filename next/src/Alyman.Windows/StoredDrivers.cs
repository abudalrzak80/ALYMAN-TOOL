using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Alyman.Core.Drivers;

namespace Alyman.Windows;

/// <summary>A maker's driver package in the Windows driver store, with what its INF says.</summary>
/// <param name="Folder">Its folder in the driver store; null when Windows did not say.</param>
/// <param name="Catalogs">The catalogs its INF names for this kind of Windows.</param>
/// <param name="UsbIds">The USB IDs it names, one a line, as <see cref="Alyman.Core.Pc.AutoHeal.InfNames"/> reads them.</param>
public sealed record StoredDriver(DriverPackage Package, InfInfo Inf, string? Folder, IReadOnlyList<string> Catalogs, string UsbIds);

/// <summary>
/// The makers' drivers in Windows (oemNN.inf), read straight from Windows' own files. "pnputil /enum-drivers" gives the
/// same list, but it is another program: slow to start, its words are translated, and on some PCs it ends with an error
/// (the driver store is busy, one bad package) and gives nothing. An INF is read once and again only when it changed.
/// </summary>
public static partial class StoredDrivers
{
    private const long MostBytes = 32L << 20;

    private sealed record Kept(DateTime Written, long Length, StoredDriver Driver);

    private static readonly ConcurrentDictionary<string, Kept> Known = new(StringComparer.OrdinalIgnoreCase);

    private static string InfFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF");

    [GeneratedRegex(@"^oem\d+\.inf$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Published();

    [GeneratedRegex(@"(?<![A-Za-z0-9_\\&])USB\\VID_[0-9A-Fa-f]{4}[A-Za-z0-9_&]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UsbId();

    /// <summary>Every package, in the order of its number. Throws <see cref="IOException"/> only when Windows' INF folder cannot be listed.</summary>
    public static IReadOnlyList<StoredDriver> Read(CancellationToken ct = default)
    {
        List<FileInfo> files;
        try { files = new DirectoryInfo(InfFolder).EnumerateFiles("oem*.inf").Where(f => Published().IsMatch(f.Name)).ToList(); }
        catch (UnauthorizedAccessException e) { throw new IOException("ما قدرت أقرأ مجلد التعاريف: " + e.Message, e); }
        var found = new ConcurrentBag<StoredDriver>();
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, f => { if (One(f) is { } d) found.Add(d); });
        var there = files.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in Known.Keys.Where(k => !there.Contains(k))) Known.TryRemove(gone, out _);
        return found.OrderBy(d => Number(d.Package.Published)).ToList();
    }

    private static int Number(string published) => int.TryParse(published.AsSpan(3, published.Length - 7), out int n) ? n : int.MaxValue;

    private static StoredDriver? One(FileInfo f)
    {
        try
        {
            if (Known.TryGetValue(f.Name, out var kept) && kept.Written == f.LastWriteTimeUtc && kept.Length == f.Length) return kept.Driver;
            if (f.Length > MostBytes) return null;
            string text = File.ReadAllText(f.FullName);
            var inf = DriverCleaner.ParseInf(text);
            string? path = StorePath(f.Name);
            var ids = UsbId().Matches(text).Select(m => m.Value.ToUpperInvariant()).Distinct(StringComparer.Ordinal);
            var driver = new StoredDriver(
                new DriverPackage(f.Name.ToLowerInvariant(), path is null ? f.Name.ToLowerInvariant() : Path.GetFileName(path), inf.Provider, inf.ClassName, inf.VersionText),
                inf, path is null ? null : Path.GetDirectoryName(path), DriverCatalog.InfCatalogs(text), string.Join('\n', ids));
            Known[f.Name] = new Kept(f.LastWriteTimeUtc, f.Length, driver);
            return driver;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }       // taken away, or being written, at this very moment
    }

    /// <summary>
    /// The package's INF in the driver store, under its own name ("…\FileRepository\qcser.inf_amd64_1a2b\qcser.inf"); null when it
    /// has none. Asked from Windows itself: its registry shows only the drivers it needs to start, the others are in a part
    /// it opens for itself alone.
    /// </summary>
    private static string? StorePath(string published)
    {
        var path = new char[1024];
        if (!Native.SetupGetInfDriverStoreLocationW(Path.Combine(InfFolder, published), IntPtr.Zero, null, path, path.Length, out _)) return null;
        string full = new(path, 0, Math.Max(0, Array.IndexOf(path, '\0')));
        return File.Exists(full) ? full : null;
    }

    private static class Native
    {
        [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetupGetInfDriverStoreLocationW(string file, IntPtr platform, string? locale, [Out] char[] buffer, int size, out int required);
    }
}
