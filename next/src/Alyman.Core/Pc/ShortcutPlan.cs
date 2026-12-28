namespace Alyman.Core.Pc;

/// <summary>A desktop shortcut as Windows reports it.</summary>
public sealed record ShortcutInfo(string Path, string Target, string Icon);

/// <summary>What to do with the desktop shortcuts so the program shows its own icon there.</summary>
/// <param name="Fix">Shortcuts to point at the running exe and its icon.</param>
/// <param name="Create">True when a new "ALYMAN TOOL" shortcut should be made.</param>
public sealed record ShortcutWork(IReadOnlyList<ShortcutInfo> Fix, bool Create);

/// <summary>
/// The desktop shortcut rules. A shortcut to this exe keeps its name and place but always shows the exe's
/// own icon. One "ALYMAN TOOL" shortcut is made only once: if the owner deletes it, it stays deleted.
/// A shortcut of ours whose exe is gone (the program was moved) follows the program. Shortcuts to anything
/// else, such as the old "Alyman tech" one of version 10, are never touched.
/// </summary>
public static class ShortcutPlan
{
    public const string Name = "ALYMAN TOOL.lnk";

    /// <summary>A place the program is installed in, not a copy that is only passing through.</summary>
    public static bool IsInstallPlace(string exe, bool onFixedDrive, string tempDir)
    {
        ArgumentNullException.ThrowIfNull(exe);
        ArgumentNullException.ThrowIfNull(tempDir);
        // Windows paths on any OS (the tests run on Linux too): "C:\..." or "\\server\share\..."
        if (!onFixedDrive || !System.Text.RegularExpressions.Regex.IsMatch(exe, @"^([A-Za-z]:\\|\\\\[^\\]+\\)")) return false;
        string dir = Parent(exe);
        string temp = tempDir.TrimEnd('\\', '/');
        if (temp.Length > 0 && (dir.Equals(temp, StringComparison.OrdinalIgnoreCase) || dir.StartsWith(temp + "\\", StringComparison.OrdinalIgnoreCase))) return false;
        // a browser download, a zip opened in place, or a shop kit on an external disk (Windows calls those fixed too)
        return !dir.Split('\\').Any(p => p.StartsWith(ShopKit.FolderPrefix, StringComparison.OrdinalIgnoreCase) || p.Equals("Downloads", StringComparison.OrdinalIgnoreCase) || p.Equals("Temp", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The icon a shortcut to <paramref name="exe"/> should show.</summary>
    public static string IconFor(string exe) => exe + ",0";

    /// <param name="exe">The running exe, full path.</param>
    /// <param name="shortcuts">Every .lnk on the user's and the public desktop.</param>
    /// <param name="exists">Whether a file exists (the targets of old shortcuts).</param>
    /// <param name="madeBefore">True when the program already made its shortcut once.</param>
    /// <param name="installPlace">See <see cref="IsInstallPlace"/>.</param>
    public static ShortcutWork Decide(string exe, IReadOnlyList<ShortcutInfo> shortcuts, Func<string, bool> exists, bool madeBefore, bool installPlace)
    {
        ArgumentNullException.ThrowIfNull(exe);
        ArgumentNullException.ThrowIfNull(shortcuts);
        ArgumentNullException.ThrowIfNull(exists);
        var fix = new List<ShortcutInfo>();
        bool ours = false;
        foreach (var s in shortcuts)
        {
            bool toThis = Same(s.Target, exe);
            // our own shortcut left behind when the program moved: it follows the program
            bool moved = !toThis && installPlace
                && FileName(s.Path).Equals(Name, StringComparison.OrdinalIgnoreCase)
                && s.Target.Length > 0 && s.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !exists(s.Target);
            if (!toThis && !moved) continue;
            ours = true;
            if (moved || !IconOk(s.Icon, exe)) fix.Add(s);
        }
        return new ShortcutWork(fix, !ours && !madeBefore && installPlace);
    }

    /// <summary>No icon of its own (Windows then shows the exe's) or exactly the exe's.</summary>
    private static bool IconOk(string icon, string exe)
    {
        string i = (icon ?? string.Empty).Trim();
        return i.Length == 0 || i == ",0" || i.Equals(IconFor(exe), StringComparison.OrdinalIgnoreCase);
    }

    private static string Parent(string path) { int i = path.LastIndexOfAny(['\\', '/']); return i < 0 ? string.Empty : path[..i]; }

    private static string FileName(string path) => path[(path.LastIndexOfAny(['\\', '/']) + 1)..];

    private static bool Same(string a, string b) =>
        a.Length > 0 && string.Equals(a.Trim().Trim('"'), b, StringComparison.OrdinalIgnoreCase);
}
