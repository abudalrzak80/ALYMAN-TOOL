using System.Text.RegularExpressions;

namespace Alyman.Core.Programs;

/// <summary>A program in Microsoft's list: its newest version, and the fingerprint of the file that names all versions.</summary>
public sealed record ListedProgram(string Id, string Latest, string Hash);

/// <summary>The newest version of a program: where its description lies in Microsoft's list, and its fingerprint.</summary>
public sealed record ListedVersion(string Version, string Path, string Sha256);

/// <summary>One installer a maker offers: for which Windows, of which make, from where, and the fingerprint of the file.</summary>
/// <param name="Kind">exe, nullsoft, inno, burn, msi, wix…; "zip/nullsoft" for one that lies in a zip.</param>
/// <param name="Inside">Its place in the zip.</param>
public sealed record ListedInstaller(string Arch, string Kind, string Scope, string Language, Uri Url, string Sha256, string Inside);

/// <summary>
/// Microsoft's list of programs for Windows (the one behind winget), read without winget: a Windows LTSC has none, and a
/// freshly installed Windows has one that does not work yet. The list is signed by Microsoft and names the fingerprint of
/// each program's file, that one names the fingerprint of the newest version's description, and the description names the
/// maker's address and the fingerprint of the installer: from the signature to the installer nothing is taken on trust.
/// </summary>
public static partial class ProgramList
{
    public const string Base = "https://cdn.winget.microsoft.com/cache/";
    public static Uri Index { get; } = new(Base + "source2.msix");
    /// <summary>Where the list lies in the package.</summary>
    public const string IndexInside = "Public/index.db";
    public const string Publisher = "Microsoft Corporation";

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.+_\-]{2,120}$", RegexOptions.CultureInvariant)]
    private static partial Regex Id();

    [GeneratedRegex(@"^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256();

    [GeneratedRegex(@"^manifests(/[A-Za-z0-9+_\-][A-Za-z0-9.+_\-]*){3,12}$", RegexOptions.CultureInvariant)]
    private static partial Regex ManifestPath();

    public static bool IsId(string? id) => id is not null && Id().IsMatch(id);
    public static bool IsSha256(string? sum) => sum is not null && Sha256().IsMatch(sum);

    /// <summary>The programs asked for, out of the list's database. Null when it is not such a list; a program it does not have is left out.</summary>
    public static IReadOnlyDictionary<string, ListedProgram>? Read(byte[] database, IReadOnlyCollection<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (SqliteTable.Rows(database, "packages") is not { Count: > 0 } rows) return null;
        var want = ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new Dictionary<string, ListedProgram>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows)
            if (r is [_, string id, _, _, string latest, _, _, byte[] { Length: 32 } hash, ..] && want.Contains(id) && IsId(id))
                found[id] = new ListedProgram(id, latest, Convert.ToHexStringLower(hash));
        return found;
    }

    public static Uri VersionsUrl(ListedProgram p)
    {
        ArgumentNullException.ThrowIfNull(p);
        return new Uri(Base + "packages/" + p.Id + "/" + p.Hash[..8] + "/versionData.mszyml");
    }

    public static Uri DescriptionUrl(ListedVersion v)
    {
        ArgumentNullException.ThrowIfNull(v);
        return new Uri(Base + v.Path);
    }

    /// <summary>The newest version out of a program's file (its fingerprint must have been checked before).</summary>
    public static ListedVersion? Newest(byte[] packed, string latest)
    {
        if (MsZip.Open(packed, 8 * 1024 * 1024) is not { } bytes || YamlLite.Read(System.Text.Encoding.UTF8.GetString(bytes)) is not { } y) return null;
        var all = y["vD"].Items;
        return (all.FirstOrDefault(v => v["v"].Text == latest) ?? (all.Count > 0 ? all[0] : null)) is { } n
            && n["v"].Text is { Length: > 0 } version && n["rP"].Text is { } path && ManifestPath().IsMatch(path) && IsSha256(n["s256H"].Text)
            ? new ListedVersion(version, path, n["s256H"].Text!.ToLowerInvariant()) : null;
    }

    /// <summary>The installers out of a version's description. Null when it is about another program or cannot be read.</summary>
    public static IReadOnlyList<ListedInstaller>? Installers(string description, string id)
    {
        if (YamlLite.Read(description) is not { } y || !string.Equals(y["PackageIdentifier"].Text, id, StringComparison.OrdinalIgnoreCase)) return null;
        var list = new List<ListedInstaller>();
        foreach (var i in y["Installers"].Items)
        {
            // what an installer does not say itself stands at the top, for all of them
            YamlNode Of(string name) => i.Names.TryGetValue(name, out var own) ? own : y[name];
            string kind = Lower(Of("InstallerType").Text), inner = Lower(Of("NestedInstallerType").Text);
            if (!Uri.TryCreate(i["InstallerUrl"].Text, UriKind.Absolute, out var url) || url.Scheme != "https" || !IsSha256(i["InstallerSha256"].Text)) continue;
            var inside = Of("NestedInstallerFiles").Items;
            list.Add(new ListedInstaller(Lower(i["Architecture"].Text), kind == "zip" ? "zip/" + inner : kind, Lower(Of("Scope").Text), Of("InstallerLocale").Text ?? string.Empty, url,
                i["InstallerSha256"].Text!.ToLowerInvariant(), inside.Count == 1 ? inside[0]["RelativeFilePath"].Text ?? string.Empty : string.Empty));
        }
        return list;
    }

    private static string Lower(string? s) => (s ?? string.Empty).Trim().ToLowerInvariant();

    private static bool Fits(string language) => language.Length == 0 || language.StartsWith("en", StringComparison.OrdinalIgnoreCase) || language.Equals("neutral", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The installer that fits a part of our own catalogue: of the kind ALYMAN knows how to run, from the maker's own
    /// address. Everything else in the list is passed over. For the whole PC before for one user.
    /// </summary>
    public static ListedInstaller? Choose(IEnumerable<ListedInstaller> installers, ProgramPart part)
    {
        ArgumentNullException.ThrowIfNull(installers);
        ArgumentNullException.ThrowIfNull(part);
        return installers.Where(i => i.Arch == part.Arch && i.Kind == part.Kind && Fits(i.Language) && Official(i.Url, part.From))
            .OrderBy(i => i.Scope switch { "machine" => 0, "" => 1, _ => 2 }).FirstOrDefault();
    }

    /// <summary>Whether an address is the maker's: "samsung.com/" is that site and what is under it, "github.com/ip7z/7zip/" one place of a site.</summary>
    public static bool Official(Uri? url, string from)
    {
        ArgumentNullException.ThrowIfNull(from);
        if (url is not { Scheme: "https", IsDefaultPort: true } || url.UserInfo.Length > 0) return false;
        int slash = from.IndexOf('/', StringComparison.Ordinal);
        string site = from[..slash], place = from[slash..];
        return (url.Host.Equals(site, StringComparison.OrdinalIgnoreCase) || url.Host.EndsWith("." + site, StringComparison.OrdinalIgnoreCase))
            && url.AbsolutePath.StartsWith(place, StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"(?:^|,)\s*O=(?:""(?<n>(?:[^""]|"""")+)""|(?<n>[^,""]+))", RegexOptions.CultureInvariant)]
    private static partial Regex Organisation();

    /// <summary>Who signed, out of a certificate's subject: exactly that company, not one whose name only contains it.</summary>
    public static bool IsSigner(string? subject, string company)
    {
        if (subject is null) return false;
        var all = Organisation().Matches(subject);
        return all.Count == 1 && all[0].Groups["n"].Value.Replace("\"\"", "\"", StringComparison.Ordinal).Trim().Equals(company, StringComparison.OrdinalIgnoreCase);
    }
}
