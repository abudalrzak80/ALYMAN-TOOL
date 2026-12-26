using System.Xml.Linq;

namespace Alyman.Core.Makers;

/// <summary>A line of a Lenovo model's list: where a package is described, and the sum of that description.</summary>
public sealed record LenovoEntry(Uri Url, string Kind, string Sha256);

/// <summary>
/// Lenovo's lists, the ones Lenovo System Update works with, for business and home models: one per machine type and
/// Windows, and a description of its own for every package with the devices it is for.
/// </summary>
public static class LenovoCatalog
{
    /// <summary>This Windows' list first, then the other one: many a home model has its drivers only in one of them.</summary>
    public static IReadOnlyList<Uri> ListsOf(PcModel model, int build)
    {
        ArgumentNullException.ThrowIfNull(model);
        Uri At(string windows) => new("https://download.lenovo.com/catalog/" + model.Code + "_" + windows + ".xml");
        return build >= 22000 ? [At("Win11"), At("Win10")] : [At("Win10"), At("Win11")];
    }

    /// <summary>The Windows a list is for, by its address.</summary>
    public static int WindowsOf(Uri list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return list.AbsolutePath.EndsWith("_Win11.xml", StringComparison.Ordinal) ? 11 : 10;
    }

    public static IReadOnlyList<LenovoEntry> Entries(Stream list) => MakerPackages.Load(list).Descendants("package")
        .Select(p => (At: ((string?)p.Element("location") ?? string.Empty).Trim(), Kind: ((string?)p.Element("category") ?? string.Empty).Trim(),
            Sum: ((string?)p.Elements("checksum").FirstOrDefault(c => ((string?)c.Attribute("type") ?? string.Empty).Equals("sha256", StringComparison.OrdinalIgnoreCase)) ?? string.Empty).Trim().ToLowerInvariant()))
        .Where(p => p.Sum.Length == 64 && !p.Kind.Contains("BIOS", StringComparison.OrdinalIgnoreCase) && !p.Kind.Contains("Firmware", StringComparison.OrdinalIgnoreCase))
        .Select(p => Uri.TryCreate(p.At, UriKind.Absolute, out var u) && MakerPackages.IsTrusted(PcMaker.Lenovo, u) ? new LenovoEntry(u, p.Kind, p.Sum) : null)
        .OfType<LenovoEntry>().DistinctBy(e => e.Url).ToList();

    /// <summary>What a description says; null when it is no driver package, or names no device.</summary>
    /// <param name="forWindows">The Windows whose list it stands in.</param>
    public static MakerPackage? Package(Stream description, LenovoEntry entry, int forWindows)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var x = MakerPackages.Load(description).Root;
        if (x is null || (string?)x.Element("PackageType")?.Attribute("type") != "2") return null;      // 2 = a driver; the others are programs, BIOS and firmware
        var file = x.Element("Files")?.Element("Installer")?.Elements("File").FirstOrDefault();
        string name = ((string?)file?.Element("Name") ?? string.Empty).Trim();
        if (file is null || name.Length == 0 || name.IndexOfAny(['/', '\\', '?', '%', '#']) >= 0 || !Uri.TryCreate(entry.Url, name, out var url)) return null;
        // a device can also be named to say that the package is not for a PC that has it
        var ids = x.Descendants().Where(e => e.Name.LocalName == "HardwareID" || e.Name.LocalName == "_PnPID" && !e.Ancestors("Not").Any()).Select(e => (string?)e);
        var p = new MakerPackage(PcMaker.Lenovo, Path.GetFileNameWithoutExtension(name), ((string?)x.Element("Title")?.Elements("Desc").FirstOrDefault() ?? string.Empty).Trim(), MakerPackages.ClassOf(entry.Kind),
            (string?)x.Attribute("version") ?? string.Empty, MakerPackages.Date((string?)x.Element("ReleaseDate")), url, MakerPackages.Size((string?)file.Element("Size")),
            ((string?)file.Element("CRC") ?? string.Empty).Trim().ToLowerInvariant(), MakerPackages.CleanIds(ids), forWindows);
        return MakerPackages.Usable(p) ? p : null;
    }
}
