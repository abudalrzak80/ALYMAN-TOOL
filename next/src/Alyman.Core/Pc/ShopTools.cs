using System.Text.Json;
using System.Text.RegularExpressions;

namespace Alyman.Core.Pc;

/// <summary>A flashing tool the technician registered by hand (never guessed from a file name).</summary>
/// <param name="Families">The phone families it serves (keys of <see cref="ShopTools.Families"/>); "All" serves every phone.</param>
public sealed record ShopTool(string Id, string Name, string Path, IReadOnlyList<string> Families);

/// <summary>A program whose icon stands on the desktop: the name under the icon, and the exe behind it.</summary>
public sealed record DesktopProgram(string Name, string Path);

/// <summary>Tools\shop-tools.json at the station.</summary>
public sealed record ShopToolFile(int Version, IReadOnlyList<ShopTool> Tools)
{
    public static ShopToolFile Empty { get; } = new(1, []);
}

/// <summary>
/// «مركز الأدوات»: the technician's own list of flashing tools (Chimera, Pandora, TFT, UnlockTool…), each with the
/// phones it is for. A phone's card offers the tools that serve it; ALYMAN opens the chosen one and stays quiet while
/// it runs. Nothing is detected from names: what is listed is what the technician added.
/// </summary>
public static partial class ShopTools
{
    public const string FileName = "shop-tools.json";
    public const int MaxTools = 40;
    public const string All = "All";

    /// <summary>The families a tool can be for (the DriverFamily names a phone's mode reports), with their Arabic names.</summary>
    public static IReadOnlyList<(string Key, string Word)> Families { get; } =
    [
        ("Samsung", "سامسونج"), ("MediaTek", "ميدياتك"), ("Qualcomm", "كوالكوم"), ("Unisoc", "يونيسوك / SPD"),
        ("Huawei", "هواوي / هونر"), ("Apple", "آيفون"), ("Adb", "ADB / Fastboot (كل الماركات)"), (All, "كل الجوالات"),
    ];

    [GeneratedRegex(@"^[A-Za-z]:\\[^<>""|?*\r\n]+\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExePath();

    /// <summary>A full local path to an .exe (C:\…\Tool.exe); nothing relative, no network path, no other file type.</summary>
    public static bool IsExePath(string? path) => path is { Length: <= 260 } p && ExePath().IsMatch(p) && !p.Contains(@"\..\", StringComparison.Ordinal);

    /// <summary>
    /// A program that can be on the list: not one of Windows' own. Those run all the time (a "tool" cmd.exe would always count
    /// as open), and the icon stubs Windows Installer keeps in its folder are no programs at all.
    /// </summary>
    public static bool MayAdd(string? path, string windowsFolder)
    {
        ArgumentNullException.ThrowIfNull(windowsFolder);
        string windows = windowsFolder.TrimEnd('\\');
        return IsExePath(path) && (windows.Length == 0 || !path!.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>What «أضف أداة» offers of the desktop: every program once, by name, without what is on the list already and this program itself.</summary>
    public static IReadOnlyList<DesktopProgram> Offer(IEnumerable<DesktopProgram> desktop, ShopToolFile file, string? self, string windowsFolder)
    {
        ArgumentNullException.ThrowIfNull(desktop);
        ArgumentNullException.ThrowIfNull(file);
        var had = file.Tools.Select(t => t.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (self is not null) had.Add(self);
        return desktop.Where(d => MayAdd(d.Path, windowsFolder) && !had.Contains(d.Path))
            .DistinctBy(d => d.Path, StringComparer.OrdinalIgnoreCase).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static IReadOnlyList<string> CleanFamilies(IEnumerable<string>? families)
    {
        var known = Families.Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        var list = (families ?? []).Where(known.Contains).Distinct(StringComparer.Ordinal).ToList();
        return list.Contains(All) || list.Count == 0 ? [All] : list;
    }

    public static bool Serves(ShopTool tool, string family)
    {
        ArgumentNullException.ThrowIfNull(tool);
        return tool.Families.Contains(All) || tool.Families.Contains(family, StringComparer.Ordinal);
    }

    /// <summary>The tool added (or, for a path already listed, renamed and given new families). The same file when nothing is valid.</summary>
    public static ShopToolFile Add(ShopToolFile file, string name, string path, IEnumerable<string>? families, string? id = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!IsExePath(path)) return file;
        string n = (name ?? string.Empty).Trim();
        if (n.Length == 0) n = System.IO.Path.GetFileNameWithoutExtension(path.Replace('\\', '/'));
        if (n.Length > 60) n = n[..60];
        var old = file.Tools.FirstOrDefault(t => t.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        var tool = new ShopTool(old?.Id ?? id ?? Guid.NewGuid().ToString("N")[..10], n, path, CleanFamilies(families));
        var rest = file.Tools.Where(t => !ReferenceEquals(t, old)).ToList();
        if (old is null && rest.Count >= MaxTools) return file;
        rest.Add(tool);
        return file with { Tools = rest.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList() };
    }

    /// <summary>The list with the tools of an earlier copy that are missing in it.</summary>
    public static ShopToolFile Join(ShopToolFile here, ShopToolFile copy)
    {
        ArgumentNullException.ThrowIfNull(here);
        ArgumentNullException.ThrowIfNull(copy);
        var file = here;
        foreach (var t in copy.Tools.Where(t => !here.Tools.Any(h => h.Path.Equals(t.Path, StringComparison.OrdinalIgnoreCase))))
            file = Add(file, t.Name, t.Path, t.Families, file.Tools.Any(h => h.Id == t.Id) ? null : t.Id);
        return file;
    }

    public static ShopToolFile Remove(ShopToolFile file, string id)
    {
        ArgumentNullException.ThrowIfNull(file);
        return file with { Tools = file.Tools.Where(t => t.Id != id).ToList() };
    }

    public static ShopToolFile SetFamilies(ShopToolFile file, string id, IEnumerable<string>? families)
    {
        ArgumentNullException.ThrowIfNull(file);
        return file with { Tools = file.Tools.Select(t => t.Id == id ? t with { Families = CleanFamilies(families) } : t).ToList() };
    }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string Serialize(ShopToolFile file) => JsonSerializer.Serialize(file, Options);

    /// <summary>Whether the text is a tools list at all (see <see cref="SafeFile"/>).</summary>
    public static bool IsGood(string json)
    {
        try { return JsonSerializer.Deserialize<ShopToolFile>(json)?.Tools is not null; }
        catch (JsonException) { return false; }
    }

    /// <summary>Reads the file; anything odd counts as empty, and entries with a bad path are dropped.</summary>
    public static ShopToolFile Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 256 * 1024) return ShopToolFile.Empty;
        try
        {
            var f = JsonSerializer.Deserialize<ShopToolFile>(json);
            if (f?.Tools is null) return ShopToolFile.Empty;
            var good = f.Tools.Where(t => t is not null && !string.IsNullOrWhiteSpace(t.Id) && t.Id.Length <= 32 && IsExePath(t.Path))
                .GroupBy(t => t.Id, StringComparer.Ordinal).Select(g => g.First())
                .Select(t => t with { Name = string.IsNullOrWhiteSpace(t.Name) ? System.IO.Path.GetFileNameWithoutExtension(t.Path.Replace('\\', '/')) : t.Name.Trim(), Families = CleanFamilies(t.Families) })
                .Take(MaxTools).ToList();
            return new ShopToolFile(1, good);
        }
        catch (JsonException) { return ShopToolFile.Empty; }
    }
}
