using System.Globalization;
using System.Text.RegularExpressions;

namespace Alyman.Core.Drivers;

/// <summary>
/// Whether a driver package is made for this Windows. Two places say it: the product names of the Microsoft catalog
/// ("Windows 11 Client, version 24H2 and later"), and, for certain, the package's own INF, whose sections name the
/// first Windows build they are for ("NTamd64.10.0...22000").
/// </summary>
public static partial class WindowsFit
{
    /// <summary>What a product name of the catalog stands for: its first Windows build.</summary>
    private static readonly (Regex Name, int Build)[] Names =
    [
        (Rx(@"\b26H1\b"), 28000), (Rx(@"\b26H2\b"), 26300), (Rx(@"\b25H2\b"), 26200), (Rx(@"\b24H2\b"), 26100), (Rx(@"\b23H2\b"), 22631), (Rx(@"\b22H2\b"), 22621),
        (Rx(@"Windows - Client[^,]*, version 21H2|Windows 11[^,]*, version 21H2"), 22000), (Rx(@"Vibranium|version 2004|version 20H2|version 21H1"), 19041),
        (Rx(@"version 1909"), 18363), (Rx(@"version 1903"), 18362), (Rx(@"version 1809"), 17763), (Rx(@"version 1803"), 17134),
        (Rx(@"Fall Creators|version 1709"), 16299), (Rx(@"(?<!Fall )Creators Update|version 1703"), 15063), (Rx(@"Anniversary|version 1607"), 14393),
        (Rx(@"Windows 10 and later|Windows 10 S and Later"), 10240), (Rx(@"Windows 8\.1 and later"), 9600),
    ];

    private static Regex Rx(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>The first Windows build a catalog row is for; null when its products name none that is known (Windows 7, a server…).</summary>
    public static int? MinBuild(string? products)
    {
        if (string.IsNullOrWhiteSpace(products)) return null;
        int? min = null;
        foreach (var (name, b) in Names)
            if (name.IsMatch(products) && (min is null || b < min)) min = b;
        return min;
    }

    /// <summary>
    /// The word the catalog's product names use for this build. A common part has a thousand rows there and a search shows
    /// 25, mostly for the newest Windows 11: with this word in the search they are the ones for this Windows. Empty when none.
    /// 26H2 is 25H2 with its features turned on, and the catalog has no drivers of its own for it: its word is still 25H2.
    /// </summary>
    public static string Word(int build) => build switch
    {
        >= 28000 => "26H1", >= 26200 => "25H2", >= 26100 => "24H2", >= 22621 => "22H2", >= 22000 => "21H2",
        >= 19041 => "Vibranium", >= 18362 => "1903", >= 17763 => "1809", _ => string.Empty,
    };

    private static readonly int[] Releases = [28000, 26200, 26100, 22621, 22000, 19041, 18362, 17763];

    /// <summary>The words of every Windows whose drivers fit this build ("…and later"), this Windows' own first.</summary>
    public static IReadOnlyList<string> Words(int build) => Releases
        .Where(b => b <= build).Select(Word).Distinct(StringComparer.Ordinal).ToList();

    [GeneratedRegex(@"^NT(?<arch>[a-z0-9]*)(?:\.(?<major>\d*))?(?:\.(?<minor>\d*))?(?:\.(?<type>(?:0x)?[0-9a-f]*))?(?:\.(?<suite>(?:0x)?[0-9a-f]*))?(?:\.(?<build>\d*))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Decoration();

    /// <summary>What a 64-bit Windows 10/11 client makes of "NTamd64.10.0...22000": its rank (higher wins), or null when it is not for it.</summary>
    private static long? RankOf(string decoration, int build)
    {
        var m = Decoration().Match(decoration.Trim());
        if (!m.Success || !m.Groups["arch"].Value.Equals("amd64", StringComparison.OrdinalIgnoreCase)) return null;
        static int Num(Group g) => int.TryParse(g.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0;
        if (m.Groups["type"].Value is { Length: > 0 } t && t.TrimStart('0', 'x', 'X') is not ("1" or "")) return null;      // 1 = a workstation; servers only: not this one
        int major = Num(m.Groups["major"]), minor = Num(m.Groups["minor"]), first = Num(m.Groups["build"]);
        if (major > 10 || major == 10 && minor > 0 || major == 10 && first > build) return null;
        bool client = m.Groups["type"].Value.TrimStart('0', 'x', 'X') == "1";      // of two alike, the one that names workstations: Intel lists its laptop cards only there
        return ((long)major << 48) + ((long)minor << 40) + ((long)first << 1) + (client ? 1 : 0);
    }

    /// <summary>
    /// Whether the INF gives this Windows a driver for one of the keys: for each maker's list Windows takes the section
    /// with the highest version that fits it, and only that one. True when the INF does not say (never refused on a guess).
    /// </summary>
    public static bool InfFits(string infText, IReadOnlyList<string> keys, int build)
    {
        ArgumentNullException.ThrowIfNull(infText);
        var sections = Sections(infText);
        if (!sections.TryGetValue("Manufacturer", out var makers)) return true;
        bool named = false;
        foreach (var line in makers)
        {
            string[] parts = line[(line.IndexOf('=', StringComparison.Ordinal) + 1)..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return true;                     // no Windows versions at all: an odd INF, left to Windows to judge
            string models = parts[0].Trim('"');
            bool Names(string decoration) => sections.TryGetValue(models + "." + decoration, out var body) && Pc.AutoHeal.InfNames(string.Join('\n', body), keys);
            named |= parts.Skip(1).Any(Names);
            string? best = parts.Skip(1).Select(d => (Decoration: d, Rank: RankOf(d, build))).Where(x => x.Rank is not null).OrderByDescending(x => x.Rank).Select(x => x.Decoration).FirstOrDefault();
            if (best is not null && Names(best)) return true;
        }
        return !named;
    }

    /// <summary>
    /// The hardware IDs the INF has a driver for on a 64-bit Windows of this build, whole and exactly as written: a
    /// package made for one brand's computers names the chip only together with that brand, and is for no other card.
    /// </summary>
    public static IReadOnlySet<string> IdsFor(string infText, int build)
    {
        ArgumentNullException.ThrowIfNull(infText);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sections = Sections(infText);
        if (!sections.TryGetValue("Manufacturer", out var makers)) return ids;
        foreach (var line in makers)
        {
            string[] parts = line[(line.IndexOf('=', StringComparison.Ordinal) + 1)..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            string? best = parts.Skip(1).Select(d => (Decoration: d, Rank: RankOf(d, build))).Where(x => x.Rank is not null).OrderByDescending(x => x.Rank).Select(x => x.Decoration).FirstOrDefault();
            if (best is null || !sections.TryGetValue(parts[0].Trim('"') + "." + best, out var models)) continue;
            foreach (var m in models)      // %name% = install section, hardware ID, compatible ID…
                foreach (var id in m[(m.IndexOf('=', StringComparison.Ordinal) + 1)..].Split(',', StringSplitOptions.TrimEntries).Skip(1))
                    if (id.Trim('"') is { Length: > 0 } x && x.Contains('\\', StringComparison.Ordinal)) ids.Add(x);
        }
        return ids;
    }

    /// <summary>The INF's sections and their lines, without comments. A section that appears twice is one section.</summary>
    private static Dictionary<string, List<string>> Sections(string text)
    {
        var all = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        List<string>? cur = null;
        foreach (var raw in text.Split('\n'))
        {
            string line = raw;
            int c = line.IndexOf(';', StringComparison.Ordinal);
            if (c >= 0) line = line[..c];
            line = line.Trim();
            if (line.Length == 0) continue;
            if (line[0] == '[' && line.IndexOf(']', StringComparison.Ordinal) is > 1 and var end)
            {
                string name = line[1..end].Trim();
                if (!all.TryGetValue(name, out cur)) all[name] = cur = [];
            }
            else cur?.Add(line);
        }
        return all;
    }
}
