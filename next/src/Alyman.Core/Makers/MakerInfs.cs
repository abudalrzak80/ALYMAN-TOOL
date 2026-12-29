using System.Text.RegularExpressions;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;

namespace Alyman.Core.Makers;

/// <summary>What of a package goes to Windows: the driver itself, then what only adds to it (its own settings, its app part).</summary>
/// <param name="Named">The package has a driver that names the part, if perhaps for another Windows.</param>
public sealed record InfChoice(IReadOnlyList<string> Drivers, IReadOnlyList<string> Extras, bool Named);

/// <summary>
/// Chooses the INF files for a part out of a maker's package, which holds a driver for each Windows and often for several
/// cards. A driver is taken only when it names the part by one of its own IDs, for this Windows, and Microsoft signed it.
/// </summary>
public static partial class MakerInfs
{
    /// <summary>The setup class of the app part of a driver ("SWC\…"), which another INF asks for by name.</summary>
    public const string ComponentClass = "{5c4c3332-344d-483c-8739-259e934c9cc8}";

    /// <summary>What is written into the board or a device itself: never installed from here.</summary>
    private const string FirmwareClass = "{f2e7dd72-6468-4e36-b6f1-6488f42c1b52}";

    [GeneratedRegex(@"^[ \t]*ComponentIDs?[ \t]*=[ \t]*(?<ids>[^;\r\n]+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex ComponentIds();

    /// <summary>The folder of a network driver for the small Windows that sets up the big one: it names the same card and has the same date, and is not for daily use.</summary>
    [GeneratedRegex(@"(?:^|[\\/])WinPE[\\/]", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ForSetup();

    /// <param name="infs">Every INF of the package: its path and its text.</param>
    /// <param name="isSigned">Whether Microsoft signed this one, asked only for those that are for the part.</param>
    public static InfChoice Choose(IEnumerable<(string Path, string Text)> infs, IReadOnlyList<PcPart> parts, int build, Func<string, string, bool> isSigned)
    {
        ArgumentNullException.ThrowIfNull(infs);
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(isSigned);
        var texts = infs.Where(i => !ForSetup().IsMatch(i.Path)).ToList();
        var all = texts.Select(i => (i.Path, i.Text, Kind: PcParts.InfClass(i.Text), Ids: WindowsFit.IdsFor(i.Text, build))).Where(i => i.Ids.Count > 0).ToList();
        static bool Names(PcPart p, IReadOnlySet<string> ids) => PcParts.OwnIds(p).Any(ids.Contains);
        // the driver that a broken part has now is no answer for it
        static bool Helps(PcPart p, string kind, string text) => PcParts.SameKind(p, kind) && (p.Code == 0 || p.Version.Length == 0 || p.Version != NetStick.DriverVersion(text).Version);

        var drivers = Newest(all.Where(i => i.Kind is not (PcParts.ExtensionClass or ComponentClass or FirmwareClass) && parts.Any(p => Names(p, i.Ids) && Helps(p, i.Kind, i.Text)) && isSigned(i.Path, i.Text)));
        if (drivers.Count == 0) return new([], [], texts.Any(i => AutoHeal.InfNames(i.Text, parts.SelectMany(PcParts.OwnIds).ToList())));
        // one package can hold a driver of another name for every Windows since 7, and not all of them say for which: the one Windows itself
        // would take is enough, which is the one that names the part most exactly, then the newest
        var best = parts.Select(p => (Own: PcParts.OwnIds(p).ToList(), Part: p))
            .Select(p => drivers.Where(i => Names(p.Part, i.Ids) && Helps(p.Part, i.Kind, i.Text)).OrderBy(i => p.Own.FindIndex(i.Ids.Contains)).ThenByDescending(i => Age(i.Text)).Select(i => i.Path).FirstOrDefault()).ToHashSet();
        drivers.RemoveAll(i => !best.Contains(i.Path));
        var extras = Newest(all.Where(i => i.Kind == PcParts.ExtensionClass && parts.Any(p => Names(p, i.Ids)) && isSigned(i.Path, i.Text)));
        // an app part is asked for by the driver or by its extension
        var wanted = drivers.Concat(extras).SelectMany(i => ComponentIds().Matches(i.Text).SelectMany(m => m.Groups["ids"].Value.Split(',')))
            .Select(i => @"SWC\" + i.Trim().Trim('"')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var apps = wanted.Count == 0 ? [] : Newest(all.Where(i => i.Kind == ComponentClass && i.Ids.Overlaps(wanted) && isSigned(i.Path, i.Text)));
        return new(drivers.Select(i => i.Path).ToList(), extras.Concat(apps).Select(i => i.Path).ToList(), true);
    }

    /// <summary>The same INF lies in the folder of each Windows: the newest one that fits is enough.</summary>
    private static List<(string Path, string Text, string Kind, IReadOnlySet<string> Ids)> Newest(IEnumerable<(string Path, string Text, string Kind, IReadOnlySet<string> Ids)> infs) => infs
        .GroupBy(i => Leaf(i.Path), StringComparer.OrdinalIgnoreCase)
        .Select(g => g.OrderByDescending(i => Age(i.Text)).First())
        .ToList();

    /// <summary>What Windows goes by: the date, and the version only between two of the same day.</summary>
    private static (DateTime Date, Version Version) Age(string inf)
    {
        var (date, version) = NetStick.DriverVersion(inf);
        return (date, Version.TryParse(version, out var v) ? v : new Version(0, 0));
    }

    private static string Leaf(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
}
