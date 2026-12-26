using System.Globalization;
using System.Xml.Linq;

namespace Alyman.Core.Makers;

/// <summary>
/// HP's lists, the ones HP Image Assistant works with: one that names the boards and the Windows versions known for each
/// (business models: ProBook, EliteBook, ProDesk, ZBook…; HP publishes none for its home models), and one per board and
/// Windows with every device and the package for it.
/// </summary>
public static class HpCatalog
{
    private const string Home = "https://hpia.hpcloud.hp.com/ref/";
    public static readonly Uri Index = new(Home + "platformList.cab");

    /// <summary>
    /// The lists for this board, the best for this Windows first: the same Windows (10 or 11) with the closest build that is
    /// not newer, then the closest newer one, then the other Windows. Empty when HP has none for it.
    /// </summary>
    public static IReadOnlyList<Uri> ListsOf(Stream index, PcModel model, int build)
    {
        ArgumentNullException.ThrowIfNull(model);
        bool eleven = build >= 22000;
        return MakerPackages.Load(index).Descendants("Platform").Where(p => p.Elements("SystemID").Any(s => s.Value.Trim().Equals(model.Code, StringComparison.OrdinalIgnoreCase)))
            .SelectMany(p => p.Elements("OS")).Where(o => (string?)o.Element("OSArchitecture") == "64")
            // the list calls Windows 11 "10.0" too, the file does not
            .Select(o => (Version: ((string?)o.Element("IsWindows11"))?.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) == true ? "11.0" : "10.0", Release: ((string?)o.Element("OSReleaseIdFilename"))?.Trim().ToLowerInvariant() ?? string.Empty,
                Build: int.TryParse((string?)o.Element("OSBuildId"), NumberStyles.None, CultureInfo.InvariantCulture, out int b) ? b : 0))
            .Where(o => o.Build >= 10240 && o.Release.Length > 0 && o.Release.All(char.IsAsciiLetterOrDigit))
            .OrderBy(o => o.Build >= 22000 == eleven ? 0 : 1).ThenBy(o => o.Build <= build ? 0 : 1).ThenBy(o => Math.Abs(o.Build - build))
            .Select(o => { string board = model.Code.ToLowerInvariant(); return new Uri(Home + board + "/" + board + "_64_" + o.Version + "." + o.Release + ".cab"); }).Distinct().ToList();
    }

    /// <summary>The Windows a list is for, by its address.</summary>
    public static int WindowsOf(Uri list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return list.AbsolutePath.Contains("_64_11.0.", StringComparison.Ordinal) ? 11 : 10;
    }

    /// <param name="forWindows">The Windows the list is for.</param>
    public static IReadOnlyList<MakerPackage> Packages(Stream list, int forWindows)
    {
        var root = MakerPackages.Load(list).Root;
        var ids = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in root?.Element("Devices")?.Elements("Device") ?? [])
        {
            string id = ((string?)d.Element("DeviceId") ?? string.Empty).Trim();
            foreach (var u in d.Descendants("UpdateInfo"))
                if ((string?)u.Attribute("IdRef") is { Length: > 0 } sp) (ids.TryGetValue(sp, out var set) ? set : ids[sp] = []).Add(id);
        }
        var found = new List<MakerPackage>();
        foreach (var u in root?.Element("Solutions")?.Elements("UpdateInfo") ?? [])
        {
            string id = ((string?)u.Element("Id") ?? string.Empty).Trim(), kind = (string?)u.Element("Category") ?? string.Empty;
            if (!kind.StartsWith("Driver", StringComparison.OrdinalIgnoreCase) || !ids.TryGetValue(id, out var its)) continue;
            string at = ((string?)u.Element("Url") ?? string.Empty).Trim();
            if (!Uri.TryCreate(at.Contains("://", StringComparison.Ordinal) ? at : "https://" + at, UriKind.Absolute, out var url)) continue;
            var p = new MakerPackage(PcMaker.Hp, id, ((string?)u.Element("Name") ?? string.Empty).Trim(), MakerPackages.ClassOf(kind), ((string?)u.Element("Version") ?? string.Empty).Trim(),
                MakerPackages.Date((string?)u.Element("DateReleased")), url, MakerPackages.Size((string?)u.Element("Size")), ((string?)u.Element("SHA256") ?? string.Empty).Trim().ToLowerInvariant(),
                MakerPackages.CleanIds(its), forWindows);
            if (MakerPackages.Usable(p)) found.Add(p);
        }
        return found;
    }
}
