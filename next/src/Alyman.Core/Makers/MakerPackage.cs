using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Alyman.Core.Pc;

namespace Alyman.Core.Makers;

/// <summary>One driver package on a PC maker's site, as the maker's own list for this model describes it.</summary>
/// <param name="Id">The maker's number for it ("3Y57X", "sp173624", "n2jgr08w").</param>
/// <param name="Class">The kind of device, as Windows calls it; empty when the maker's words do not say.</param>
/// <param name="Sum">Lower case hex, the file must match it: its SHA-256, or its SHA-1 in Lenovo's lists of before about 2019.</param>
/// <param name="Ids">The devices it is for: whole hardware IDs or the part of one that counts ("VEN_8086&amp;DEV_15BE").</param>
/// <param name="ForWindows">10, 11, or 0 when it is for both or not said.</param>
public sealed record MakerPackage(PcMaker Maker, string Id, string Title, string Class, string Version, DateTime? Date, Uri Url, long Bytes, string Sum,
    IReadOnlyList<string> Ids, int ForWindows = 0);

public static partial class MakerPackages
{
    /// <summary>The biggest package taken (a graphics driver is over 1 GB).</summary>
    public const long MaxBytes = 3L << 30;

    /// <summary>An ID that says which device it is, not only which kind of device.</summary>
    [GeneratedRegex(@"\bVEN_(?!PNP)[0-9A-Z]{3,4}&DEV_[0-9A-F]{4}|\bVID_[0-9A-F]{4}&PID_[0-9A-F]{4}|^ACPI\\(?!PNP|VEN_PNP)[A-Z0-9_&]{6,}$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Names();

    [GeneratedRegex(@"^(?:[0-9a-f]{64}|[0-9a-f]{40})$", RegexOptions.CultureInvariant)]
    private static partial Regex Digest();

    /// <summary>Only over https, from the maker's own hosts.</summary>
    public static bool IsTrusted(PcMaker maker, Uri? url)
    {
        if (maker == PcMaker.None || url is null || !url.IsAbsoluteUri || url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length > 0) return false;
        string home = maker switch { PcMaker.Dell => "dell.com", PcMaker.Hp => "hp.com", _ => "lenovo.com" }, host = url.IdnHost.ToLowerInvariant();
        return host == home || host.EndsWith("." + home, StringComparison.Ordinal);
    }

    /// <summary>A package that can be used: a trusted address, a sum to check it by, a size, and at least one device.</summary>
    internal static bool Usable(MakerPackage p) =>
        IsTrusted(p.Maker, p.Url) && p.Url.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Digest().IsMatch(p.Sum) && p.Bytes is > 0 and <= MaxBytes && p.Ids.Count > 0;

    /// <summary>The maker's IDs in Windows' own form, without the ones that name a whole kind of device.</summary>
    internal static List<string> CleanIds(IEnumerable<string?> raw) => raw
        .Select(i => (i ?? string.Empty).Trim().Trim('\\', '&').ToUpperInvariant()).Select(i => i.StartsWith('*') ? @"ACPI\" + i[1..] : i)
        .Where(i => i.Length is > 0 and < 200 && Names().IsMatch(i)).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>How exactly a maker's ID names the part: 0 = not at all, 1 = its chip, 2 = this very board's (with its SUBSYS), 3 = and its revision.</summary>
    internal static int Match(PcPart part, string id)
    {
        foreach (var own in part.Ids)
            for (int at = 0; (at = own.IndexOf(id, at, StringComparison.OrdinalIgnoreCase)) >= 0; at++)
            {
                int end = at + id.Length;
                if ((at == 0 || own[at - 1] is '\\' or '&') && (end == own.Length || own[end] == '&'))
                    return id.Contains("SUBSYS_", StringComparison.Ordinal) ? id.Contains("&REV_", StringComparison.Ordinal) ? 3 : 2 : 1;
            }
        return 0;
    }

    [GeneratedRegex(@"\bCC_([0-9A-F]{4})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PciClass();

    /// <summary>What kind of device the part is: as Windows has it, or as the part itself says when it has no driver yet. Empty when neither does.</summary>
    internal static string KindOf(PcPart part)
    {
        if (part.Class.Length > 0) return part.Class;
        if (part.Ids.Any(i => i.StartsWith("HDAUDIO", StringComparison.OrdinalIgnoreCase) || i.StartsWith("INTELAUDIO", StringComparison.OrdinalIgnoreCase) || i.StartsWith(@"ACP\", StringComparison.OrdinalIgnoreCase))) return "MEDIA";
        string code = part.Ids.Select(i => PciClass().Match(i)).FirstOrDefault(m => m.Success)?.Groups[1].Value ?? string.Empty;
        return code.ToUpperInvariant() switch
        {
            "0200" or "0280" => "Net",
            "0300" or "0302" or "0380" => "Display",
            "0401" or "0403" => "MEDIA",
            ['0', '1', ..] => "SCSIAdapter",
            ['0', '6', ..] or "0C05" or "0780" or "1180" or "1101" => "System",
            _ => part.Ids.Any(i => i.StartsWith(@"USB\Class_E0", StringComparison.OrdinalIgnoreCase)) ? "Bluetooth" : string.Empty,
        };
    }

    /// <summary>
    /// The packages for a part, the best first: made for this Windows, for its kind of device, naming the part most exactly,
    /// the newest. The lists keep old versions of a driver, and also name devices that a package only looks for: see
    /// <see cref="MakerTries"/> for how they are gone through.
    /// </summary>
    public static IReadOnlyList<MakerPackage> For(PcPart part, IEnumerable<MakerPackage> all, int build)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(all);
        int windows = build >= 22000 ? 11 : 10;
        string kind = KindOf(part);
        return all.Select(p => (Package: p, Match: p.Ids.Count == 0 ? 0 : p.Ids.Max(i => Match(part, i)))).Where(x => x.Match > 0)
            .OrderBy(x => x.Package.ForWindows == 0 || x.Package.ForWindows == windows ? 0 : 1)
            .ThenBy(x => kind.Length == 0 || x.Package.Class.Length == 0 || x.Package.Class.Equals(kind, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenByDescending(x => Math.Min(x.Match, 2)).ThenByDescending(x => x.Package.Date ?? DateTime.MinValue)
            .Select(x => x.Package).DistinctBy(p => p.Url).ToList();
    }

    /// <summary>
    /// What the maker's site is asked for: the parts without a working driver that Microsoft has nothing for, and those on
    /// Windows' general driver when it is known that Microsoft has nothing for them either.
    /// </summary>
    /// <param name="general">Whether Microsoft's library answered for every part.</param>
    public static IReadOnlyList<PcPart> Open(IEnumerable<PcPart> parts, IReadOnlyList<PcDriverUpdate> found, bool general)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var served = PcDrivers.Served(found);
        return parts.Where(p => !served.Contains(p.InstanceId) && (PcParts.Need(p) == PartNeed.Missing || general && PcParts.Need(p) == PartNeed.Generic)).ToList();
    }

    /// <summary>The packages that could give this part something: for one that works, only those from after its driver.</summary>
    public static IReadOnlyList<MakerPackage> Worth(PcPart part, IEnumerable<MakerPackage> all, int build)
    {
        ArgumentNullException.ThrowIfNull(part);
        return For(part, all, build).Where(p => part.Code != 0 || PcDrivers.Newer(string.Empty, p.Date, part.Version, part.Date)).ToList();
    }

    /// <summary>One line for each package, with every part it is for. Which driver of it fits shows only once it is opened.</summary>
    public static IReadOnlyList<PcDriverUpdate> Offers(IReadOnlyList<PcPart> open, IReadOnlyList<MakerPackage> all, int build)
    {
        ArgumentNullException.ThrowIfNull(open);
        return open.Select(p => (Part: p, Packages: Worth(p, all, build))).Where(x => x.Packages.Count > 0)
            .GroupBy(x => x.Packages[0].Url).Select(g => Offer(g.First().Packages[0], g.Select(x => x.Part).ToList())).ToList();
    }

    public static PcDriverUpdate Offer(MakerPackage p, IReadOnlyList<PcPart> parts)
    {
        ArgumentNullException.ThrowIfNull(p);
        ArgumentNullException.ThrowIfNull(parts);
        var first = parts.OrderByDescending(x => x.Code != 0).ThenBy(x => x.InstanceId, StringComparer.OrdinalIgnoreCase).First();
        string name = first.Name.Length > 0 ? first.Name : p.Title;
        return new PcDriverUpdate(string.Empty, p.Url.AbsoluteUri, p.Title, first.Class.Length > 0 ? first.Class : p.Class, PcModels.NameOf(p.Maker), PcParts.OwnIds(first).FirstOrDefault() ?? string.Empty,
            p.Date, p.Version, p.Bytes, parts.Count > 1 ? name + "  (+" + (parts.Count - 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" : name,
            first.Version, first.Date, first.Inf, DriverSource.Maker, first.Code, PcParts.Need(first) == PartNeed.Generic, parts.Select(x => x.InstanceId).ToList());
    }

    /// <summary>The setup class for a maker's own word for a kind of device. The order counts: "chipset onboard video" is no graphics card.</summary>
    internal static string ClassOf(string? words)
    {
        string w = words ?? string.Empty;
        bool Has(params string[] any) => any.Any(a => w.Contains(a, StringComparison.OrdinalIgnoreCase));
        return Has("Chipset", "Motherboard") ? "System" : Has("Network", "Wireless", "Ethernet", "Communications", "WLAN", "WWAN") ? "Net" : Has("Bluetooth") ? "Bluetooth"
            : Has("Graphics", "Video", "Display") ? "Display" : Has("Audio") ? "MEDIA" : Has("Camera") ? "Camera" : Has("Fingerprint", "Biometric") ? "Biometric"
            : Has("Storage", "Serial ATA") ? "SCSIAdapter" : Has("Mouse", "Keyboard", "Input") ? "HIDClass" : string.Empty;
    }

    /// <summary>Opens an XML that came from the internet: nothing outside of it is ever read.</summary>
    internal static XDocument Load(Stream xml)
    {
        using var r = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 200_000_000, IgnoreComments = true });
        return XDocument.Load(r);
    }

    internal static DateTime? Date(string? s) =>
        s is { Length: >= 10 } && DateTime.TryParseExact(s[..10], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    internal static long Size(string? s) => long.TryParse(s, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long n) ? n : 0;
}

/// <summary>
/// Goes through the packages for one part. What a try showed decides the next one: a driver that names the part but is for
/// another Windows has an older brother of the same name that may fit; one that does not name the part has none.
/// </summary>
public sealed class MakerTries(IReadOnlyList<MakerPackage> ranked, int most = 4)
{
    private readonly HashSet<string> _others = new(StringComparer.OrdinalIgnoreCase);
    private int _at, _tried;

    public MakerPackage? Next()
    {
        while (_at < ranked.Count && _tried < most)
        {
            var p = ranked[_at++];
            if (_others.Contains(p.Title)) continue;
            _tried++;
            return p;
        }
        return null;
    }

    /// <summary>This package turned out to be for other devices.</summary>
    public void NotForPart(MakerPackage p)
    {
        ArgumentNullException.ThrowIfNull(p);
        _others.Add(p.Title);
    }
}
