using System.Diagnostics;
using System.Text;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>The station's list of the technician's own flashing tools (see <see cref="ShopTools"/>).</summary>
public static class ShopToolStore
{
    private static readonly object Gate = new();

    private static string FilePath(string stationRoot) => Path.Combine(stationRoot, "Tools", ShopTools.FileName);

    public static ShopToolFile Read(string stationRoot)
    {
        try { string p = FilePath(stationRoot); return File.Exists(p) ? ShopTools.Parse(File.ReadAllText(p, Encoding.UTF8)) : ShopToolFile.Empty; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ShopToolFile.Empty; }
    }

    /// <summary>Applies a change and saves it. Returns the new list.</summary>
    public static ShopToolFile Change(string stationRoot, Func<ShopToolFile, ShopToolFile> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (Gate)
        {
            var before = Read(stationRoot);
            var after = change(before);
            if (ReferenceEquals(after, before)) return before;
            string p = FilePath(stationRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            string tmp = p + ".tmp";
            File.WriteAllText(tmp, ShopTools.Serialize(after), new UTF8Encoding(false));
            File.Move(tmp, p, overwrite: true);
            return after;
        }
    }

    /// <summary>The name the exe gives itself (its product name), else its file name.</summary>
    public static string NameOf(string exe)
    {
        try
        {
            var v = FileVersionInfo.GetVersionInfo(exe);
            string n = (v.ProductName ?? string.Empty).Trim();
            if (n.Length is > 1 and <= 60 && !n.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)) return n;
        }
        catch (Exception e) when (e is IOException or ArgumentException) { }
        return Path.GetFileNameWithoutExtension(exe);
    }
}

/// <summary>
/// «وضع الهدوء»: the tools ALYMAN opened itself, followed by their process handle (no guessing). While any of them
/// runs, ALYMAN does nothing by itself: no automatic repair, no guard putting a driver back, no question to a phone's
/// port, no driver preparation. What the technician clicks still works.
/// </summary>
public static class ToolLauncher
{
    private static readonly object Gate = new();
    private static readonly List<(Process Process, string Name)> Running = [];

    /// <summary>Raised (on a worker thread) when quiet mode starts or ends, or the list of running tools changes.</summary>
    public static event Action? Changed;

    public static bool IsQuiet { get { lock (Gate) { Prune(); return Running.Count > 0; } } }

    public static IReadOnlyList<string> Names { get { lock (Gate) { Prune(); return Running.Select(r => r.Name).Distinct().ToList(); } } }

    private static void Prune()
    {
        for (int i = Running.Count - 1; i >= 0; i--)
        {
            bool gone;
            try { gone = Running[i].Process.HasExited; } catch (InvalidOperationException) { gone = true; }
            if (gone) { Running[i].Process.Dispose(); Running.RemoveAt(i); }
        }
    }

    /// <summary>Opens a registered tool. Returns null when it started, else why not.</summary>
    public static string? Launch(ShopTool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        if (!ShopTools.IsExePath(tool.Path) || !File.Exists(tool.Path)) return "الملف مش موجود: " + tool.Path;
        Process? p;
        try
        {
            p = Process.Start(new ProcessStartInfo(tool.Path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(tool.Path)! });
        }
        catch (System.ComponentModel.Win32Exception e) { return e.Message; }
        catch (InvalidOperationException e) { return e.Message; }
        if (p is null) return null;      // handed to an already open copy: nothing to follow
        try
        {
            p.EnableRaisingEvents = true;
            p.Exited += (_, _) =>
            {
                AppLog.Info("وضع الهدوء: انسكّرت " + tool.Name);
                Changed?.Invoke();
            };
        }
        catch (InvalidOperationException) { }
        lock (Gate) Running.Add((p, tool.Name));
        AppLog.Info("وضع الهدوء: انفتحت " + tool.Name + "، اليمان ما بيلمس شي لحاله لحد ما تتسكّر");
        Changed?.Invoke();
        return null;
    }
}
