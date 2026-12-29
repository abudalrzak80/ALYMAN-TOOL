using System.Text.RegularExpressions;
using Alyman.Core.Pc;

namespace Alyman.Core.Drivers;

/// <summary>How far Windows can trust a package: Microsoft WHQL, signed by someone Windows trusts, or not signed.</summary>
public enum VaultSignature { Whql, Vendor, NotSigned }

/// <summary>One file of a vault package: its path inside the package (always '/') and its SHA-256 (lower-case hex).</summary>
public sealed record VaultFile(string Path, string Sha256);

/// <summary>A driver package the technician vetted once and keeps in the shop's vault.</summary>
public sealed record VaultPackage(
    string Name,
    string Folder,
    DateTime AddedAt,
    VaultSignature Signature,
    IReadOnlyList<string> HardwareIds,
    IReadOnlyList<VaultFile> Files);

public sealed record VaultManifest(int Version, IReadOnlyList<VaultPackage> Packages)
{
    public static VaultManifest Empty { get; } = new(1, []);
}

/// <summary>
/// The Alyman driver vault: the drivers Microsoft's catalog does not have (flash tools' own, unsigned or rare ones),
/// kept in one place with every file's SHA-256 pinned when it was added. Before anything from the vault is installed
/// every file is checked again, so a package that a box tool or anything else changed is refused.
/// This protects against changed and corrupted packages; it is not a defence against someone with admin rights on
/// this PC, who could change the manifest too.
/// </summary>
public static partial class Vault
{
    public const string ManifestName = "vault.json";
    public const string InboxName = "_Inbox";

    /// <summary>Files that change what gets installed or run. A new one of these in a package is a change too.</summary>
    private static readonly string[] Active = [".inf", ".sys", ".cat", ".dll", ".exe"];

    [GeneratedRegex(@"^[\p{L}\p{N} _\-\.\(\)]{1,60}$", RegexOptions.CultureInvariant)]
    private static partial Regex NameChars();

    /// <summary>A package name the page may send back: letters, digits, space and _-.(), up to 60, not a dot path.</summary>
    public static bool IsValidName(string? name) =>
        name is not null && NameChars().IsMatch(name) && name.Trim().Length == name.Length && !name.StartsWith('.') && !name.Contains("..", StringComparison.Ordinal)
        && !name.Equals(InboxName, StringComparison.OrdinalIgnoreCase);

    /// <summary>A free, valid name based on <paramref name="wanted"/>: cleaned, then "(2)", "(3)"… if taken.</summary>
    public static string FreeName(string wanted, IEnumerable<string> taken)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase) { InboxName };
        string clean = new string(wanted.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '_' or '-' or '.' or '(' or ')' ? c : '_').ToArray()).Trim().TrimStart('.');
        while (clean.Contains("..", StringComparison.Ordinal)) clean = clean.Replace("..", ".", StringComparison.Ordinal);
        if (clean.Length > 50) clean = clean[..50];
        clean = clean.Trim().TrimEnd('.', ' ');   // Windows cannot end a folder name with a dot or a space
        if (clean.Length == 0) clean = "package";
        string name = clean;
        for (int i = 2; used.Contains(name); i++) name = clean + " (" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
        return name;
    }

    /// <summary>The weakest signature of the package's INFs decides: one unsigned INF makes the whole package unsigned.</summary>
    public static VaultSignature Weakest(IEnumerable<VaultSignature> infs)
    {
        ArgumentNullException.ThrowIfNull(infs);
        var list = infs.ToList();
        return list.Count == 0 ? VaultSignature.NotSigned : list.Max();
    }

    /// <summary>
    /// What differs between the package as added and as it is now: a changed or missing file, or a new
    /// INF/SYS/CAT/DLL/EXE. Empty = intact. <paramref name="now"/> maps each file path ('/') to its SHA-256.
    /// </summary>
    public static IReadOnlyList<string> Differences(VaultPackage pkg, IReadOnlyDictionary<string, string> now)
    {
        ArgumentNullException.ThrowIfNull(pkg);
        ArgumentNullException.ThrowIfNull(now);
        var diff = new List<string>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in pkg.Files)
        {
            known.Add(f.Path);
            if (!now.TryGetValue(f.Path, out var h)) diff.Add("ناقص: " + f.Path);
            else if (!h.Equals(f.Sha256, StringComparison.OrdinalIgnoreCase)) diff.Add("تغيّر: " + f.Path);
        }
        foreach (var p in now.Keys.Where(p => !known.Contains(p) && Active.Any(e => p.EndsWith(e, StringComparison.OrdinalIgnoreCase))).Order(StringComparer.OrdinalIgnoreCase))
            diff.Add("ملف جديد: " + p);
        return diff;
    }

    /// <summary>Packages that list one of the keys (USB VID/PID, PCI VEN/DEV or a whole ID) among their hardware IDs.</summary>
    public static IReadOnlyList<VaultPackage> Covering(VaultManifest manifest, IReadOnlyList<string> keys)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count == 0) return [];
        return manifest.Packages.Where(p => AutoHeal.InfNames(string.Join("\n", p.HardwareIds), keys))
            .OrderBy(p => p.Signature).ThenByDescending(p => p.AddedAt).ToList();
    }

    /// <summary>The list with the packages of an earlier copy that are missing here, or are not <paramref name="sound"/> here (by name).</summary>
    public static VaultManifest Join(VaultManifest here, VaultManifest copy, IReadOnlyCollection<string> sound)
    {
        ArgumentNullException.ThrowIfNull(here);
        ArgumentNullException.ThrowIfNull(copy);
        var m = here;
        foreach (var p in copy.Packages.Where(p => IsValidName(p.Name) && IsValidName(p.Folder) && !sound.Contains(p.Name, StringComparer.OrdinalIgnoreCase))) m = With(m, p);
        return m;
    }

    public static VaultManifest With(VaultManifest m, VaultPackage pkg)
    {
        ArgumentNullException.ThrowIfNull(m);
        ArgumentNullException.ThrowIfNull(pkg);
        return m with { Packages = [.. m.Packages.Where(p => !p.Name.Equals(pkg.Name, StringComparison.OrdinalIgnoreCase)), pkg] };
    }

    public static VaultManifest Without(VaultManifest m, string name)
    {
        ArgumentNullException.ThrowIfNull(m);
        return m with { Packages = m.Packages.Where(p => !p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList() };
    }
}
