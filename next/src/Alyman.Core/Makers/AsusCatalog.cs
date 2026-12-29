using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Alyman.Core.Makers;

/// <summary>
/// What ASUS has on its support site for a model: the answer its own support page and MyASUS work with, for laptops, ready
/// made PCs and motherboards, one per Windows. For newer packages it gives a SHA-256 and the devices each is for; for older
/// ones and those of motherboards often neither: such a package is only tried for a part that has no driver, and what counts
/// is what is found in it.
/// </summary>
public static partial class AsusCatalog
{
    [GeneratedRegex(@"[A-Z].*\d|\d.*[A-Z]|[A-Z]{2,} [A-Z]{2,}", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Model();
    [GeneratedRegex(@"^(?:System (?:Product Name|manufacturer|Version)|All Series|Default string|To be filled.*|Not (?:Applicable|Specified)|INVALID|N/?A|O\.?E\.?M\.?|None)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Filler();
    [GeneratedRegex(@"\s+for\s+win.*$|\s*\bv?\d+(?:\.\d+){2,}\S*", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Extra();
    [GeneratedRegex(@"^(?<n>\d+(?:\.\d+)?)\s*(?<u>[KMG])B$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SizeText();

    /// <summary>A text that a BIOS holds where nobody wrote a name.</summary>
    internal static bool IsFiller(string s) => s.Length == 0 || Filler().IsMatch(s);

    /// <summary>A name as ASUS writes it in its addresses: "PRIME H310M-K R2.0" is PRIME-H310M-K-R20, "H81M-C/CSM" is H81M-CCSM. Empty when it is no model.</summary>
    internal static string Slug(string? name)
    {
        string s = (name ?? string.Empty).Trim();
        return IsFiller(s) || s.Length is < 3 or > 80 || !Model().IsMatch(s) ? string.Empty
            : string.Join('-', s.Replace(".", string.Empty, StringComparison.Ordinal).Replace("/", string.Empty, StringComparison.Ordinal).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>The models inside a laptop's name: "VivoBook_ASUSLaptop X515EA_X515EA" is X515EA.</summary>
    internal static IEnumerable<string> InName(string? product)
    {
        string s = (product ?? string.Empty).Trim();
        return IsFiller(s) ? [] : s.Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1].Split('_').Reverse().Where(p => p.Any(char.IsAsciiDigit)).Select(Slug).Where(n => n.Length > 0);
    }

    /// <summary>The names to ask for, the surest first. The board of a laptop bears its model; for a PC built from parts the board is the model.</summary>
    public static IReadOnlyList<string> NamesOf(PcModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        IEnumerable<string> more = Slug(model.Name) == model.Code ? [] : InName(model.Name);
        return more.Prepend(model.Code).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>This Windows' list first, then the other one: many a model has its drivers only in one of them.</summary>
    public static IReadOnlyList<Uri> ListsOf(string name, int build)
    {
        string n = Uri.EscapeDataString(name ?? string.Empty);
        Uri At(string windows) => new("https://rog.asus.com/support/webapi/product/GetPDDrivers?website=global&model=" + n + "&cpu=" + n + "&osid=" + windows);
        return build >= 22000 ? [At("52"), At("45")] : [At("45"), At("52")];
    }

    /// <summary>The Windows a list is for, by its address.</summary>
    public static int WindowsOf(Uri list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return list.Query.EndsWith("osid=52", StringComparison.Ordinal) ? 11 : 10;
    }

    /// <summary>The packages of a list; null when ASUS has no model of this name.</summary>
    /// <exception cref="InvalidDataException">It is no such list.</exception>
    public static IReadOnlyList<MakerPackage>? Packages(Stream list, int forWindows)
    {
        try
        {
            using var d = JsonDocument.Parse(list);
            if (d.RootElement.ValueKind != JsonValueKind.Object || !d.RootElement.TryGetProperty("Result", out var result)) throw new InvalidDataException("ASUS: no list");
            return result.ValueKind != JsonValueKind.Object ? null
                : Items(result, "Obj").SelectMany(g => Items(g, "Files").Select(f => Package(Text(g, "Name"), f, forWindows))).OfType<MakerPackage>().ToList();
        }
        catch (JsonException e) { throw new InvalidDataException("ASUS: no list", e); }
    }

    private static IEnumerable<JsonElement> Items(JsonElement of, string name) =>
        of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object) : [];

    private static string Text(JsonElement of, string name) =>
        of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : string.Empty;

    private static MakerPackage? Package(string group, JsonElement f, int forWindows)
    {
        if (group.Contains("BIOS", StringComparison.OrdinalIgnoreCase) || group.Contains("Firmware", StringComparison.OrdinalIgnoreCase)) return null;
        string at = f.TryGetProperty("DownloadUrl", out var u) ? Text(u, "Global") : string.Empty, kind = ClassOf(group), title = Extra().Replace(Text(f, "Title"), string.Empty).Trim();
        if (!Uri.TryCreate(at, UriKind.Absolute, out var url)) return null;
        // the model at the end of the address is only for ASUS' own count, and one package is for many models
        url = new Uri(url.GetLeftPart(UriPartial.Path));
        var ids = MakerPackages.CleanIds(Items(f, "HardwareInfoList").SelectMany(h => Text(h, "hardwareid").Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries)));
        string file = Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(url.AbsolutePath));
        var p = new MakerPackage(PcMaker.Asus, file, title.Length > 0 ? title : group, kind, Text(f, "Version").TrimStart('V', 'v'),
            MakerPackages.Date(Text(f, "ReleaseDate").Replace('/', '-')), url, Bytes(Text(f, "FileSize")), Text(f, "sha256").ToLowerInvariant(), ids, forWindows, ids.Count == 0 && kind.Length > 0 ? group + " " + title + " " + file.Replace('_', ' ') : string.Empty);
        return MakerPackages.Usable(p) ? p : null;
    }

    private static string ClassOf(string group) => group.ToUpperInvariant() switch
    {
        "LAN" => "Net",
        "SATA" => "SCSIAdapter",
        "USB" => "USB",
        var g when g.StartsWith("VGA", StringComparison.Ordinal) => "Display",
        _ => MakerPackages.ClassOf(group),
    };

    /// <summary>ASUS writes "11.25 MB"; a file without a size is none that can be fetched (a link to a shop).</summary>
    private static long Bytes(string s) => SizeText().Match(s) is { Success: true } m && double.TryParse(m.Groups["n"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double n)
        ? (long)(n * (char.ToUpperInvariant(m.Groups["u"].Value[0]) switch { 'K' => 1L << 10, 'M' => 1L << 20, _ => 1L << 30 })) : 0;
}
