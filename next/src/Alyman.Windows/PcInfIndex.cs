using System.Diagnostics;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>
/// Driver INFs that came with the tools installed on this PC (SPD/Research, HiSuite, QFIL, box software, folders on
/// the desktop…). Built only when a repair needs it, then kept on disk; only each INF's hardware IDs are kept.
/// Cloud-only files (OneDrive placeholders) are never opened, so nothing is downloaded.
/// </summary>
public static class PcInfIndex
{
    public sealed record Entry(string Path, string Ids);

    private const long MaxInfBytes = 2 * 1024 * 1024;
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan Fresh = TimeSpan.FromHours(12);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Saved? _cache;

    // Offline | RecallOnOpen | RecallOnDataAccess: not on this disk yet
    private const FileAttributes NotHere = FileAttributes.Offline | (FileAttributes)0x00040000 | (FileAttributes)0x00400000;

    private static readonly string[] SkipNames =
        ["Windows", "$Recycle.Bin", "System Volume Information", "Recovery", "PerfLogs", "ProgramData", "Users", "Program Files", "Program Files (x86)"];

    private static readonly string[] Nested = ["WindowsApps", "WinSxS", "node_modules", ".git"];

    /// <summary>Where shop tools live: Program Files, the user's desktop, downloads and documents, and folders at the root of fixed drives.</summary>
    internal static List<string> DefaultRoots()
    {
        var roots = new List<string>();
        void Add(string? p) { if (!string.IsNullOrEmpty(p) && Directory.Exists(p) && !roots.Contains(p, StringComparer.OrdinalIgnoreCase)) roots.Add(p); }
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                foreach (var dir in Directory.EnumerateDirectories(d.RootDirectory.FullName))
                    if (!SkipNames.Contains(Path.GetFileName(dir), StringComparer.OrdinalIgnoreCase)) Add(dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return roots;
    }

    /// <summary>Every INF under the roots, with the hardware IDs it names. Stops at the time budget.</summary>
    internal static List<Entry> Build(IEnumerable<string> roots, IEnumerable<string> exclude, TimeSpan budget, CancellationToken ct)
    {
        var skip = exclude.Select(e => Path.TrimEndingDirectorySeparator(Path.GetFullPath(e)) + Path.DirectorySeparatorChar).ToList();
        var list = new List<Entry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clock = Stopwatch.StartNew();
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 7, AttributesToSkip = NotHere | FileAttributes.System };
        foreach (var root in roots)
        {
            IEnumerator<string> files;
            try { files = Directory.EnumerateFiles(root, "*.inf", opts).GetEnumerator(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            using (files)
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    if (clock.Elapsed > budget) return list;
                    string f;
                    try { if (!files.MoveNext()) break; f = files.Current; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { break; }
                    if (skip.Any(s => f.StartsWith(s, StringComparison.OrdinalIgnoreCase)) || !seen.Add(f)) continue;
                    if (Nested.Any(n => f.Contains(Path.DirectorySeparatorChar + n + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))) continue;
                    try
                    {
                        if (new FileInfo(f).Length > MaxInfBytes) continue;
                        var ids = DriverCleaner.ParseInf(File.ReadAllText(f)).HardwareIds;
                        if (ids.Count > 0) list.Add(new Entry(f, string.Join("\n", ids)));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        return list;
    }

    /// <summary>
    /// The index for this PC, to look <paramref name="keys"/> up in. It is kept on disk: walking every tool folder of
    /// every drive is the heaviest thing ALYMAN can do to a PC, so it is never done just because the program started,
    /// only when a broken device is not answered by the kept index and that is older than <see cref="Fresh"/>.
    /// </summary>
    /// <param name="rebuild">Walk the folders now whatever is kept (the shop kit takes every tool's drivers along).</param>
    /// <param name="walking">Told when the folders are walked: that can take <see cref="Budget"/>, and somebody waits for it.</param>
    public static async Task<IReadOnlyList<Entry>> GetAsync(string stationRoot, IReadOnlyList<string> keys, CancellationToken ct, bool rebuild = false, Action? walking = null)
    {
        ArgumentNullException.ThrowIfNull(keys);
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _cache ??= await Task.Run(() => Load(stationRoot), ct).ConfigureAwait(false);
            if (!rebuild && _cache is { } c && (DateTime.UtcNow - c.At < Fresh || Find(c.List, keys).Any(File.Exists))) return c.List;
            walking?.Invoke();
            var list = await BackgroundWork.RunAsync("فهرسة تعاريف الأدوات", () => Build(DefaultRoots(), [stationRoot], Budget, ct), ct).ConfigureAwait(false);
            var made = new Saved(DateTime.UtcNow, list);
            _cache = made;
            Save(stationRoot, made);
            return list;
        }
        finally { Gate.Release(); }
    }

    internal sealed record Saved(DateTime At, IReadOnlyList<Entry> List);

    private static string FilePath(string stationRoot) => Path.Combine(stationRoot, "logs", "pc-infs.json");

    internal static Saved? Load(string stationRoot)
    {
        try
        {
            string p = FilePath(stationRoot);
            if (!File.Exists(p) || new FileInfo(p).Length > 64L * 1024 * 1024) return null;
            var s = System.Text.Json.JsonSerializer.Deserialize<Saved>(File.ReadAllText(p));
            // the clock can have been wrong when it was made: a date in the future is no fresh index
            return s?.List is null || s.List.Any(e => e?.Path is null || e.Ids is null) || s.At > DateTime.UtcNow.AddMinutes(5) ? null : s;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
    }

    internal static void Save(string stationRoot, Saved index)
    {
        try
        {
            string p = FilePath(stationRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p + ".tmp", System.Text.Json.JsonSerializer.Serialize(index));
            File.Move(p + ".tmp", p, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }     // built again next time, that is all
    }

    public static IReadOnlyList<string> Find(IReadOnlyList<Entry> index, IReadOnlyList<string> keys) =>
        keys.Count == 0 ? [] : index.Where(e => AutoHeal.InfNames(e.Ids, keys)).Select(e => e.Path).ToList();
}
