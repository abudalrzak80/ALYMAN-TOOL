using System.Diagnostics;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>
/// Driver INFs that came with the tools installed on this PC (SPD/Research, HiSuite, QFIL, box software, folders on
/// the desktop…). Built once in the background, kept for 30 minutes; only each INF's hardware IDs are kept.
/// Cloud-only files (OneDrive placeholders) are never opened, so nothing is downloaded.
/// </summary>
public static class PcInfIndex
{
    public sealed record Entry(string Path, string Ids);

    private const long MaxInfBytes = 2 * 1024 * 1024;
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(30);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static (DateTime At, IReadOnlyList<Entry> List)? _cache;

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

    /// <summary>The index for this PC; built on first use (or after 30 minutes), at most one build at a time.</summary>
    public static async Task<IReadOnlyList<Entry>> GetAsync(string stationRoot, CancellationToken ct)
    {
        if (_cache is { } c && DateTime.UtcNow - c.At < Fresh) return c.List;
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cache is { } again && DateTime.UtcNow - again.At < Fresh) return again.List;
            var list = await Task.Run(() => Build(DefaultRoots(), [stationRoot], Budget, ct), ct).ConfigureAwait(false);
            _cache = (DateTime.UtcNow, list);
            return list;
        }
        finally { Gate.Release(); }
    }

    /// <summary>Starts the index in the background at app start, so the first broken device does not wait for it.</summary>
    /// <summary>
    /// Builds the index in the background: 20 seconds after start (the window and the first scan come first) and at
    /// low priority, so reading the tools' folders never slows the PC down.
    /// </summary>
    public static void WarmUp(string stationRoot)
    {
        var t = new Thread(() =>
        {
            try
            {
                Thread.Sleep(TimeSpan.FromSeconds(20));
                Gate.Wait();
                try
                {
                    // built right here, on this lowest-priority thread (not handed to a normal one)
                    if (_cache is { } c && DateTime.UtcNow - c.At < Fresh) return;
                    _cache = (DateTime.UtcNow, Build(DefaultRoots(), [stationRoot], Budget, CancellationToken.None));
                }
                finally { Gate.Release(); }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { }
        }) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "inf-index" };
        t.Start();
    }

    public static IReadOnlyList<string> Find(IReadOnlyList<Entry> index, IReadOnlyList<string> keys) =>
        keys.Count == 0 ? [] : index.Where(e => AutoHeal.InfNames(e.Ids, keys)).Select(e => e.Path).ToList();
}
