using System.Xml.Linq;

namespace Alyman.Core.Makers;

/// <summary>
/// Dell's lists: one that names every model (about 1800, business and home) and one of each model's own packages. Both are
/// cabinets with an XML inside; the first gives the sum of the second, the second the sums of the packages.
/// </summary>
public static class DellCatalog
{
    public static readonly Uri Index = new("https://downloads.dell.com/catalog/CatalogIndexPC.cab");
    private static readonly Uri Home = new("https://downloads.dell.com/");
    private static readonly XNamespace Ns = "openmanage/cm/dm";

    /// <summary>Where this model's list is and its SHA-256; null when Dell has none for it.</summary>
    public static (Uri Url, string Sha256)? ListOf(Stream index, PcModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var all = MakerPackages.Load(index).Descendants(Ns + "GroupManifest").Select(g => (Group: g, Models: Models(g).ToList())).ToList();
        var hits = model.Code.Length > 0 ? all.Where(g => g.Models.Any(m => m.Id.Equals(model.Code, StringComparison.OrdinalIgnoreCase))).ToList() : [];
        // before about 2014 Dell's BIOS does not give the number: the name must then be exactly one model's
        if (hits.Count == 0 && model.Code.Length == 0)
        {
            hits = all.Where(g => g.Models.Any(m => m.Names.Contains(Plain(model.Name), StringComparer.Ordinal))).ToList();
            if (hits.SelectMany(g => g.Models).Select(m => m.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1) return null;
        }
        return hits.Select(g => g.Group.Element(Ns + "ManifestInformation")).OfType<XElement>().OrderByDescending(m => (string?)m.Attribute("version"), StringComparer.Ordinal)
            .Select(m => (Url: At(m), Sha256: Sum(m))).Where(m => m.Url is not null && m.Sha256.Length == 64).Select(m => ((Uri, string)?)(m.Url!, m.Sha256)).FirstOrDefault();
    }

    private static string Plain(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToUpperInvariant();

    /// <summary>A brand's models: "Latitude" with "E6430,E6430 ATG" is LATITUDEE6430 and LATITUDEE6430ATG.</summary>
    private static IEnumerable<(string Id, List<string> Names)> Models(XElement manifest)
    {
        foreach (var brand in manifest.Descendants(Ns + "Brand"))
        {
            string word = Plain((string?)brand.Element(Ns + "Display") ?? string.Empty);
            foreach (var m in brand.Elements(Ns + "Model"))
                yield return ((string?)m.Attribute("systemID") ?? string.Empty,
                    ((string?)m.Element(Ns + "Display") ?? string.Empty).Split(',').Select(Plain).Where(n => n.Length > 2).SelectMany(n => new[] { n, word + n }).ToList());
        }
    }

    private static Uri? At(XElement e) => (string?)e.Attribute("path") is { Length: > 0 } p && Uri.TryCreate(Home, p, out var u) && MakerPackages.IsTrusted(PcMaker.Dell, u) ? u : null;

    private static string Sum(XElement e) => (string?)e.Descendants(Ns + "Hash").FirstOrDefault(h => (string?)h.Attribute("algorithm") == "SHA256") is { } s ? s.Trim().ToLowerInvariant() : string.Empty;

    /// <summary>The model's driver packages for a 64-bit Windows 10 or 11.</summary>
    public static IReadOnlyList<MakerPackage> Packages(Stream list)
    {
        var found = new List<MakerPackage>();
        foreach (var c in MakerPackages.Load(list).Descendants(Ns + "SoftwareComponent"))
        {
            if ((string?)c.Element(Ns + "ComponentType")?.Attribute("value") != "DRVR" || At(c) is not { } url) continue;
            var windows = c.Descendants(Ns + "OperatingSystem").Where(o => (string?)o.Attribute("osArch") == "x64" && (string?)o.Attribute("majorVersion") == "10")
                .Select(o => ((string?)o.Element(Ns + "Display") ?? string.Empty).Contains("11", StringComparison.Ordinal) ? 11 : 10).Distinct().ToList();
            if (windows.Count == 0) continue;
            string title = ((string?)c.Element(Ns + "Name")?.Element(Ns + "Display") ?? string.Empty).Trim();
            var p = new MakerPackage(PcMaker.Dell, (string?)c.Attribute("releaseID") ?? string.Empty, title, MakerPackages.ClassOf((string?)c.Element(Ns + "Category")?.Element(Ns + "Display")),
                (string?)c.Attribute("vendorVersion") ?? string.Empty, MakerPackages.Date((string?)c.Attribute("dateTime")), url, MakerPackages.Size((string?)c.Attribute("size")), Sum(c),
                MakerPackages.CleanIds(c.Descendants(Ns + "Device").SelectMany(Ids)), windows.Count == 1 ? windows[0] : 0);
            if (MakerPackages.Usable(p)) found.Add(p);
        }
        return found;
    }

    /// <summary>
    /// Dell writes an ID in pieces and without the bus. PCI puts the board before its maker in SUBSYS and sound chips the
    /// other way round, so both are written. An empty board means the chip on any board.
    /// </summary>
    private static IEnumerable<string> Ids(XElement device)
    {
        static string A(XElement e, string name) => ((string?)e.Attribute(name) ?? string.Empty).Trim();
        foreach (var p in device.Elements(Ns + "PCIInfo"))
        {
            string chip = "VEN_" + A(p, "vendorID") + "&DEV_" + A(p, "deviceID"), maker = A(p, "subVendorID"), board = A(p, "subDeviceID");
            if (maker.Length != 4 || board.Length != 4) { yield return chip; continue; }
            yield return chip + "&SUBSYS_" + board + maker;
            yield return chip + "&SUBSYS_" + maker + board;
        }
        foreach (var p in device.Elements(Ns + "PnPInfo"))
        {
            string product = ((string?)p.Element(Ns + "PnPProductID") ?? string.Empty).Trim();
            if (((string?)p.Element(Ns + "ACPIID"))?.Trim() is { Length: > 0 } acpi)
            {
                yield return @"ACPI\" + acpi + product;
                yield return @"ACPI\VEN_" + acpi + "&DEV_" + product;
                // Dell writes Intel's USB Bluetooth (8087:0AAA) as a board device in most of its lists; Realtek's sound chips really are ACPI\10EC…, so it stays both
                if (acpi.Length == 4 && acpi.All(char.IsAsciiHexDigit)) yield return "VID_" + acpi + "&PID_" + product;
            }
            else if (((string?)p.Element(Ns + "PNPID"))?.Trim() is { Length: > 0 } vendor) yield return "VID_" + vendor + "&PID_" + product;
        }
    }
}
