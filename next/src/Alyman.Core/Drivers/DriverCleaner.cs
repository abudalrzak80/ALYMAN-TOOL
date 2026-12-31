using System.Globalization;
using System.Text.RegularExpressions;

namespace Alyman.Core.Drivers;

/// <summary>What a driver package's INF says about itself.</summary>
/// <param name="Version">Null when it is not a version Windows' own way; <see cref="VersionText"/> is as written.</param>
public sealed record InfInfo(string ClassGuid, DateTime? Date, Version? Version, IReadOnlyList<string> HardwareIds, IReadOnlyList<string> ServiceBinaries)
{
    /// <summary>Its maker, in plain words (the INF's own text, not the %name% it is kept under).</summary>
    public string Provider { get; init; } = string.Empty;
    /// <summary>The class by its fixed name ("Ports", "WPD"): never translated, unlike what pnputil prints.</summary>
    public string ClassName { get; init; } = string.Empty;
    public string VersionText { get; init; } = string.Empty;
}

/// <summary>One third-party driver package, with what the cleaner needs to judge it.</summary>
/// <param name="Live">A connected device uses it right now.</param>
public sealed record CleanPackage(string Published, string Original, string Provider, string ClassGuid, DateTime? Date, Version? Version,
    IReadOnlyList<string> HardwareIds, bool Live)
{
    public string Label => Provider + " · " + Original + (Version is null ? string.Empty : " · v" + Version);
}

/// <summary>An older copy that can go, and the copy that stays and covers it.</summary>
public sealed record CleanDrop(CleanPackage Package, CleanPackage KeptInstead);

/// <summary>A device Windows remembers but that is not plugged in.</summary>
public sealed record GhostDevice(string InstanceId, string ClassGuid);

/// <summary>
/// The driver conflict cleaner (ported from v10 "DRIVER CONFLICT CLEANER"). Phone boxes each install their own
/// copy of the same Qualcomm / MediaTek / Unisoc / Samsung drivers; Windows keeps every version, phones bind to a
/// random old one and COM numbers climb. Safe by construction:
/// only phone-related device classes are looked at; a package a connected device uses is never touched; the newest
/// copy of every driver family stays; an older copy goes only when every hardware ID it lists is also listed by the
/// copy that stays (a copy whose IDs could not be read stays); every removal is exported first, and the delete runs
/// without /force so Windows refuses anything in use.
/// </summary>
public static partial class DriverCleaner
{
    /// <summary>Device classes phone drivers live in, by class GUID (lower case).</summary>
    public static IReadOnlyDictionary<string, string> PhoneClasses { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["{4d36e978-e325-11ce-bfc1-08002be10318}"] = "Ports (COM)",
        ["{4d36e96d-e325-11ce-bfc1-08002be10318}"] = "Modem",
        ["{3f966bd9-fa04-4ec5-991c-d326973b5128}"] = "Android ADB",
        ["{88bae032-5a81-49f0-bc3d-a4ff138216d6}"] = "WinUSB",
        ["{eb781aaf-9c70-4523-a5df-642a87eca567}"] = "libusb-win32",
        ["{ecfb0cfd-74c4-4f52-bbf7-343461cd72ac}"] = "libusbK",
        ["{eec5ad98-8080-425f-922a-dabf3de3f69a}"] = "WPD / MTP",
        ["{36fc9e60-c465-11cf-8056-444553540000}"] = "USB",
    };

    private const string UsbClass = "{36fc9e60-c465-11cf-8056-444553540000}";

    /// <summary>Phone, modem-chip and serial-adapter makers (Qualcomm, MediaTek, Unisoc, Samsung, Huawei, Xiaomi, Google, …, FTDI, Prolific, CH340, SiLabs).</summary>
    public static IReadOnlySet<string> PhoneVids { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "05C6", "0E8D", "1782", "04E8", "12D1", "2717", "18D1", "22B8", "1004", "0BB4", "2A70", "22D9", "2D95", "339B", "05AC",
        "0403", "067B", "1A86", "10C4", "19D2", "17EF", "0FCE", "1F3A", "2207",
    };

    [GeneratedRegex(@"\b(?:USB|USBSTOR|HID|SWD|ACPI|PCI|BTHENUM|WPDBUSENUM)\\[A-Za-z0-9_&\-\.]+", RegexOptions.CultureInvariant)]
    private static partial Regex HardwareId();

    [GeneratedRegex(@"^\s*ClassGuid\s*=\s*(\{[0-9A-Fa-f\-]{36}\})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ClassGuidLine();

    [GeneratedRegex(@"^\s*DriverVer\s*=\s*([0-9/]+)\s*(?:,\s*([0-9.]+))?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DriverVerLine();

    [GeneratedRegex(@"^\s*(Provider|Class)\s*=\s*(.+?)\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex HeadLine();

    [GeneratedRegex(@"^\s*""?([^""=]+?)""?\s*=\s*(?:""((?:[^""]|"""")*)""|([^;]*))", RegexOptions.CultureInvariant)]
    private static partial Regex StringLine();

    [GeneratedRegex(@"^\s*ServiceBinary\s*=\s*""?([^""]+?)""?\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ServiceBinaryLine();

    [GeneratedRegex(@"VID_([0-9A-F]{4})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Vid();

    /// <summary>Reads the parts of an INF the driver pages use. IDs that stand in the [Strings] section are only words, and passed over.</summary>
    public static InfInfo ParseInf(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string guid = string.Empty, provider = string.Empty, className = string.Empty, versionText = string.Empty;
        var words = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        DateTime? date = null;
        Version? version = null;
        var ids = new List<string>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);        // a graphics driver names thousands
        var bins = new List<string>();
        bool inStrings = false, plainStrings = false, inVersion = false;
        foreach (var raw in text.Split('\n'))
        {
            // the plain [Strings]: [Strings.040d] and the like are its translations. Read before the comment is cut off: a text may hold a ';'
            if (plainStrings && raw.AsSpan().TrimStart() is { Length: > 0 } said && said[0] is not ('[' or ';') && StringLine().Match(raw) is { Success: true } w)
            {
                words.TryAdd(w.Groups[1].Value.Trim(), (w.Groups[2].Success ? w.Groups[2].Value.Replace("\"\"", "\"", StringComparison.Ordinal) : w.Groups[3].Value).Trim());
                continue;
            }
            int semi = raw.IndexOf(';', StringComparison.Ordinal);
            string line = (semi >= 0 ? raw[..semi] : raw).Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('['))
            {
                inStrings = line.StartsWith("[Strings", StringComparison.OrdinalIgnoreCase);
                plainStrings = line.StartsWith("[Strings]", StringComparison.OrdinalIgnoreCase);
                inVersion = line.StartsWith("[Version]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (inStrings) continue;
            if (inVersion && HeadLine().Match(line) is { Success: true } head)
            {
                string value = head.Groups[2].Value.Trim('"').Trim();
                if (head.Groups[1].Value.Equals("Class", StringComparison.OrdinalIgnoreCase)) className = value;
                else provider = value;
                continue;
            }
            if (guid.Length == 0 && ClassGuidLine().Match(line) is { Success: true } g) guid = g.Groups[1].Value.ToLowerInvariant();
            else if (date is null && DriverVerLine().Match(line) is { Success: true } d)
            {
                if (DateTime.TryParseExact(d.Groups[1].Value, ["MM/dd/yyyy", "M/d/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)) date = dt;
                if (d.Groups[2].Success)
                {
                    versionText = d.Groups[2].Value;
                    if (System.Version.TryParse(versionText, out var v)) version = v;
                }
            }
            else if (ServiceBinaryLine().Match(line) is { Success: true } b) { if (!bins.Contains(b.Groups[1].Value.Trim(), StringComparer.OrdinalIgnoreCase)) bins.Add(b.Groups[1].Value.Trim()); }
            else if (line.Contains('=', StringComparison.Ordinal))
                foreach (Match m in HardwareId().Matches(line[(line.IndexOf('=', StringComparison.Ordinal) + 1)..]))
                    if (known.Add(m.Value)) ids.Add(m.Value.ToLowerInvariant());
        }
        string Plain(string s) => s.Length > 2 && s[0] == '%' && s[^1] == '%' && words.TryGetValue(s[1..^1], out var plain) ? plain : s;
        return new InfInfo(guid, date, version, ids, bins) { Provider = Plain(provider), ClassName = Plain(className), VersionText = versionText };
    }

    public static bool IsPhoneClass(string classGuid) => PhoneClasses.ContainsKey(classGuid);

    /// <summary>Older copies that can go. Only phone classes; live packages and the newest of each family stay.</summary>
    public static IReadOnlyList<CleanDrop> Plan(IEnumerable<CleanPackage> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        var drops = new List<CleanDrop>();
        var families = packages.Where(p => IsPhoneClass(p.ClassGuid))
            .GroupBy(p => (p.Original.ToLowerInvariant(), p.Provider.ToLowerInvariant(), p.ClassGuid.ToLowerInvariant()));
        foreach (var family in families)
        {
            var ranked = family.OrderByDescending(p => p.Date ?? DateTime.MinValue).ThenByDescending(p => p.Version ?? new Version(0, 0)).ToList();
            if (ranked.Count < 2) continue;
            var newest = ranked[0];
            var covers = new HashSet<string>(newest.HardwareIds, StringComparer.OrdinalIgnoreCase);
            foreach (var old in ranked.Skip(1))
            {
                if (old.Live) continue;                                       // in use right now
                if (old.HardwareIds.Count == 0) continue;                     // could not read what it serves: keep
                if (old.HardwareIds.All(covers.Contains)) drops.Add(new CleanDrop(old, newest));
            }
        }
        return drops;
    }

    /// <summary>A remembered, unplugged device worth forgetting: a phone maker's, or in a phone class other than plain USB.</summary>
    public static bool IsGhostToClean(GhostDevice d)
    {
        ArgumentNullException.ThrowIfNull(d);
        if (d.InstanceId.StartsWith(@"ROOT\", StringComparison.OrdinalIgnoreCase) || d.InstanceId.StartsWith(@"HTREE\", StringComparison.OrdinalIgnoreCase)
            || d.InstanceId.StartsWith(@"SWD\MSRRAS", StringComparison.OrdinalIgnoreCase)) return false;   // software-made: leave alone
        bool phoneVid = Vid().Match(d.InstanceId) is { Success: true } m && PhoneVids.Contains(m.Groups[1].Value);
        return phoneVid || (IsPhoneClass(d.ClassGuid) && !d.ClassGuid.Equals(UsbClass, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Where a ServiceBinary lands, for the DIRIDs Windows drivers use (%12% drivers, %11% System32, %10% Windows);
    /// null for any other: never guess a path.
    /// </summary>
    public static string? ResolveBinary(string serviceBinary, string windowsDir)
    {
        ArgumentNullException.ThrowIfNull(serviceBinary);
        string s = serviceBinary.Trim();
        string w = windowsDir.TrimEnd('\\');
        string? r = s.StartsWith("%12%", StringComparison.Ordinal) ? w + @"\System32\drivers" + s[4..]
            : s.StartsWith("%11%", StringComparison.Ordinal) ? w + @"\System32" + s[4..]
            : s.StartsWith("%10%", StringComparison.Ordinal) ? w + s[4..]
            : null;
        return r is null || r.Contains('%', StringComparison.Ordinal) ? null : r;
    }
}
