using System.Globalization;
using System.Text;

namespace Alyman.Core.Pc;

/// <summary>Something on the Windows drive that a format wipes and the kit can take along.</summary>
/// <param name="Id">What the page calls it by: it never names a path.</param>
/// <param name="Kind">desktop, documents, downloads, pictures, videos, music (of one user), home (another folder of the user), homefiles (single files in the user's folder), root (a folder at C:\), files (single files at C:\).</param>
/// <param name="User">Whose it is; empty for C:\.</param>
/// <param name="Mine">Of the user ALYMAN runs as.</param>
/// <param name="Cloud">Files that are only in OneDrive: they are not on this disk, so nothing of them is lost or copied.</param>
public sealed record WipedItem(string Id, string Kind, string Name, string User, bool Mine, string Path, int Files, long Bytes, int Cloud);

/// <summary>One of the technician's own folders in a kit.</summary>
/// <param name="Folder">Where it is in the kit, e.g. "Files\Desktop".</param>
public sealed record KitFiles(string Folder, string Kind, string Name, string User, bool Mine, int Files, long Bytes);

/// <summary>One file of a kit with its fingerprint, as it was read on the old PC.</summary>
public sealed record KitFile(string Sha256, long Bytes, string Path);

/// <summary>The rules of a kit that is read back and checked, and of what goes where on the new Windows.</summary>
public static class KitRules
{
    public const string ListName = "kit-files.txt";
    public const string MapName = "Disk-Map.txt";
    /// <summary>The technician's own files.</summary>
    public const string FilesFolder = "Files";
    /// <summary>The drivers of this PC's network cards and disk controllers, for the setup of Windows itself.</summary>
    public const string SetupFolder = "Setup-Drivers";

    /// <summary>The biggest file FAT32 can hold, which most sticks still come with.</summary>
    public const long Fat32Limit = uint.MaxValue;

    /// <summary>Folders of the station that stay behind: they are made again, or are only of use on this very Windows.</summary>
    private static readonly HashSet<string> Leave = new(StringComparer.OrdinalIgnoreCase)
    { "logs", "Temp", "NetStick", "DriverBackup", "Backups", FilesFolder, SetupFolder };

    private static readonly HashSet<string> LeaveFiles = new(StringComparer.OrdinalIgnoreCase)
    { ShopKit.ManifestName, ShopKit.RestoredName, ShopKit.ReadmeName, ShopKit.AppsName, ListName, MapName };

    /// <summary>Whether a folder right under the station goes into the kit. Everything the technician put there does.</summary>
    public static bool TakesFolder(string name) => !Leave.Contains(name ?? string.Empty) && !(name ?? string.Empty).StartsWith(ShopKit.FolderPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a file right under the station goes into the kit; the program itself is copied on its own.</summary>
    public static bool TakesFile(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return !LeaveFiles.Contains(name) && !name.StartsWith("ALYMAN.exe", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("private-key", StringComparison.OrdinalIgnoreCase)       // the key that signs updates never travels on a stick
            && !name.EndsWith(".old", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What Windows itself has at C:\. Anything else there was put by somebody.</summary>
    private static readonly HashSet<string> OfWindows = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Windows.old", "Program Files", "Program Files (x86)", "Program Files (Arm)", "ProgramData", "Users", "PerfLogs", "Recovery", "$Recycle.Bin", "System Volume Information",
        "$WinREAgent", "$Windows.~BT", "$Windows.~WS", "$GetCurrent", "$SysReset", "Windows10Upgrade", "MSOCache", "Documents and Settings", "Config.Msi", "OneDriveTemp", "inetpub", "ESD", "Boot", "EFI",
    };

    public static bool IsOfWindows(string name) => OfWindows.Contains(name ?? string.Empty);

    /// <summary>A folder's name and nothing more: safe to put under C:\ or a user's folder.</summary>
    public static bool IsPlainName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 255 && name is not ("." or "..") && name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) < 0
        && !name.Any(char.IsControl) && !name.EndsWith('.') && !name.EndsWith(' ');

    /// <summary>A path under the kit: never a drive, never a way out.</summary>
    public static bool IsInside(string? path) =>
        !string.IsNullOrWhiteSpace(path) && path.Split('\\') is var parts && parts.All(IsPlainName);

    private static readonly Dictionary<string, string> Known = new(StringComparer.Ordinal)
    {
        ["desktop"] = "Desktop", ["documents"] = "Documents", ["downloads"] = "Downloads", ["pictures"] = "Pictures", ["videos"] = "Videos", ["music"] = "Music",
    };

    public static IReadOnlyCollection<string> KnownKinds => Known.Keys;

    /// <summary>The user's folders by their names on disk, whatever language Windows shows them in.</summary>
    public static string KnownFolder(string kind) => Known.GetValueOrDefault(kind, string.Empty);

    /// <summary>Where an item goes in the kit: "Files\Desktop", "Files\Users\Ali\Desktop", "Files\C\Tools".</summary>
    public static string FolderFor(WipedItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        string place = item.Kind switch { "root" => @"C\" + item.Name, "files" => "C-Files", "home" => @"Home\" + item.Name, "homefiles" => "Home-Files", _ => KnownFolder(item.Kind) };
        return FilesFolder + "\\" + (item.Kind is "root" or "files" || item.Mine ? place : "Users\\" + item.User + "\\" + place);
    }

    /// <summary>A part's name as a folder the setup of Windows can show: "Realtek PCIe GbE Family Controller".</summary>
    public static string SafeName(string? name)
    {
        string s = new((name ?? string.Empty).Select(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_' ? c : ' ').ToArray());
        s = string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (s.Length > 40) s = s[..40].TrimEnd();
        return s.Length == 0 ? "Driver" : s;
    }

    // ---------- the list of files ----------

    public static string WriteList(IEnumerable<KitFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var sb = new StringBuilder();
        sb.AppendLine("# ALYMAN kit: SHA-256, size, file");
        foreach (var f in files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
            sb.Append(f.Sha256).Append('\t').Append(f.Bytes.ToString(CultureInfo.InvariantCulture)).Append('\t').AppendLine(f.Path);
        return sb.ToString();
    }

    /// <summary>A line that is not one of ours is left out; a path that leads out of the kit never comes back.</summary>
    public static IReadOnlyList<KitFile> ReadList(string? text)
    {
        var list = new List<KitFile>();
        foreach (var line in (text ?? string.Empty).Split('\n'))
        {
            string[] p = line.TrimEnd('\r').Split('\t');
            if (p.Length != 3 || p[0].Length != 64 || !p[0].All(char.IsAsciiHexDigit)) continue;
            if (!long.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out long size) || !IsInside(p[2])) continue;
            list.Add(new KitFile(p[0].ToUpperInvariant(), size, p[2]));
        }
        return list;
    }

    /// <summary>
    /// A driver that waits in the driver store for its device: every device it names is one that is plugged in (a box's
    /// dongle, a printer, a programmer). The parts inside a PC get their drivers from Windows Update for the new Windows.
    /// </summary>
    public static bool IsForPlugged(IReadOnlySet<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return ids.Count > 0 && ids.All(i => i.StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase) || i.StartsWith(@"FTDIBUS\", StringComparison.OrdinalIgnoreCase)
            || i.StartsWith(@"USBSTOR\", StringComparison.OrdinalIgnoreCase) || i.StartsWith(@"USBPRINT\", StringComparison.OrdinalIgnoreCase));
    }
}
