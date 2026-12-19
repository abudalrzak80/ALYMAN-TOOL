using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Alyman.Core.Pc;

/// <summary>A program installed on the PC, as Windows lists it under "Apps".</summary>
public sealed record InstalledApp(string Name, string Version, string Publisher)
{
    public bool ShopTool => ShopKit.IsShopTool(Name, Publisher);
}

/// <summary>What a shop kit holds; written next to it as kit.json.</summary>
public sealed record KitManifest(
    int Version,
    string Machine,
    string Source,
    string Windows,
    DateTime Created,
    string AppVersion,
    string DriverBackup,
    int VaultPackages,
    IReadOnlyList<InstalledApp> Apps);

/// <summary>A drive the kit can be written to.</summary>
public sealed record KitTarget(string Root, string Label, string Kind, long FreeBytes);

/// <summary>
/// The shop kit: everything the shop needs on a new PC (or after a format) in one folder: the station (vault,
/// Drivers, Tools, reports), a copy of every driver of this PC, the tool itself, and the list of programs to install.
/// </summary>
public static partial class ShopKit
{
    public const string ManifestName = "kit.json";
    public const string RestoredName = "kit-restored.txt";
    public const string ReadmeName = "READ-ME.txt";
    public const string AppsName = "Programs.txt";

    /// <summary>Station folders the kit carries (Jobs: the customer log). Logs, screenshots and old removal backups stay behind.</summary>
    public static IReadOnlyList<string> Folders { get; } = ["Drivers", "Tools", "Reports", "Jobs"];

    /// <summary>Room kept free on the target beyond what the kit needs.</summary>
    public const long Margin = 512L * 1024 * 1024;

    [GeneratedRegex(
        @"SP ?Flash|QFIL|QPST|Qualcomm|\bOdin|Unlock ?Tool|Chimera|Miracle|\bUMT\b|Ultimate Multi|Octopl?us|Z3X|\bEFT\b|Hydra|Pandora|\bDFT\b|\bTFM\b|Sigma ?Key|Infinity[- ]?Box|\bNCK\b|"
        + @"Samsung|Kies|Smart ?Switch|iTunes|3uTools|libusb|Griffin|Medusa|Easy ?JTAG|MediaTek|\bMTK\b|\bSPD\b|Spreadtrum|Unisoc|Research ?Download|Upgrade ?Download|"
        + @"HiSuite|Huawei|\bHonor\b|Xiaomi|Mi ?Flash|Mi ?PC ?Suite|\bOppo\b|Realme|\bVivo\b|\bADB\b|Fastboot|platform-tools|Android|Cheetah|Halabtech|Borneo|\bFRP\b|"
        + @"Avenger|Furious|Volcano|\bCM2\b|\bBST\b|Smart-?Clip|Phoenix ?Service|Flash ?Tool|Tenorshare|iMyFone|Dr\.? ?Fone|ReiBoot|Magisk|AnyDesk|TeamViewer|WinRAR|7-Zip",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ShopWords();

    [GeneratedRegex(@"[^A-Za-z0-9_\-]", RegexOptions.CultureInvariant)]
    private static partial Regex Unsafe();

    /// <summary>A flash/repair tool, a phone suite or a shop utility (remote help, archives).</summary>
    public static bool IsShopTool(string? name, string? publisher) =>
        ShopWords().IsMatch(name ?? string.Empty) || (publisher is not null && ShopWords().IsMatch(publisher) && !string.IsNullOrWhiteSpace(name));

    /// <summary>"ALYMAN-Kit_SHOP-PC_2026-12-10_1430": only safe characters, whatever the machine is called.</summary>
    public static string FolderName(string machine, DateTime when)
    {
        string m = Unsafe().Replace(machine ?? string.Empty, "-").Trim('-');
        if (m.Length == 0) m = "PC";
        if (m.Length > 30) m = m[..30];
        return "ALYMAN-Kit_" + m + "_" + when.ToString("yyyy-MM-dd_HHmm", CultureInfo.InvariantCulture);
    }

    /// <summary>Enough room for <paramref name="needBytes"/> plus the margin.</summary>
    public static bool Fits(long freeBytes, long needBytes) => needBytes >= 0 && freeBytes - Margin >= needBytes;

    [GeneratedRegex(@"^[A-Z]:\\$", RegexOptions.CultureInvariant)]
    private static partial Regex DriveRoot();

    /// <summary>"E:\" and nothing else: the page names a drive, never a path.</summary>
    public static bool IsDriveRoot(string? root) => root is not null && DriveRoot().IsMatch(root);

    /// <summary>
    /// This Windows on this PC. The machine name alone is not enough: a PC keeps its name after a format.
    /// <paramref name="install"/> is a fingerprint of this Windows install (it changes with a format, not with updates).
    /// </summary>
    public static string Here(string machine, string install) =>
        (machine ?? string.Empty).Trim().ToUpperInvariant() + "|" + (install ?? string.Empty).Trim().ToUpperInvariant();

    /// <summary>The kit was made on another PC (or on this one before a format) and was not set up on this Windows yet.</summary>
    public static bool NeedsRestore(KitManifest? kit, IEnumerable<string> restoredOn, string here) =>
        kit is not null && !kit.Source.Equals(here, StringComparison.OrdinalIgnoreCase)
        && !restoredOn.Any(m => m.Trim().Equals(here, StringComparison.OrdinalIgnoreCase));

    /// <summary>Room for the export of every driver: the biggest earlier backup of this PC plus a fifth, else 2 GB.</summary>
    public static long DriversEstimate(IEnumerable<long> earlierBackups)
    {
        long max = earlierBackups?.DefaultIfEmpty(0).Max() ?? 0;
        return max > 0 ? max + max / 5 : 2L * 1024 * 1024 * 1024;
    }

    /// <summary>Shop tools first, then the rest; each group by name; duplicates dropped.</summary>
    public static IReadOnlyList<InstalledApp> Sort(IEnumerable<InstalledApp> apps) =>
        apps.Where(a => !string.IsNullOrWhiteSpace(a.Name))
            .GroupBy(a => a.Name.Trim(), StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(a => a.ShopTool ? 0 : 1).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();

    public static string AppsText(KitManifest kit)
    {
        ArgumentNullException.ThrowIfNull(kit);
        var sb = new StringBuilder();
        sb.AppendLine("البرامج المنصّبة على " + kit.Machine + " (" + kit.Created.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ")");
        sb.AppendLine();
        sb.AppendLine("== أدوات المحل (نصّبها على الكمبيوتر الجديد) ==");
        foreach (var a in kit.Apps.Where(a => a.ShopTool)) sb.AppendLine("  " + Line(a));
        sb.AppendLine();
        sb.AppendLine("== باقي البرامج ==");
        foreach (var a in kit.Apps.Where(a => !a.ShopTool)) sb.AppendLine("  " + Line(a));
        return sb.ToString();
    }

    private static string Line(InstalledApp a) =>
        a.Name.Trim() + (a.Version.Length > 0 ? "  " + a.Version.Trim() : string.Empty) + (a.Publisher.Length > 0 ? "  (" + a.Publisher.Trim() + ")" : string.Empty);

    public static string Readme(KitManifest kit)
    {
        ArgumentNullException.ThrowIfNull(kit);
        int tools = kit.Apps.Count(a => a.ShopTool);
        return string.Join(Environment.NewLine,
            "حقيبة نقل محل اليمان",
            "من الكمبيوتر: " + kit.Machine + "  ·  " + kit.Windows,
            "التاريخ: " + kit.Created.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "  ·  ALYMAN " + kit.AppVersion,
            string.Empty,
            "على الكمبيوتر الجديد (أو بعد الفورمات):",
            "  1. انسخ هالمجلد كامل لـ C:\\ALYMAN (أو شغّل من الفلاشة نفسها).",
            "  2. شغّل ALYMAN.exe.",
            "  3. بالصفحة الرئيسية اكبس «ركّب المحل»: بيرجّع التعاريف، بيفحص الخزنة، وبيجهّز تعاريف كل أوضاع الجوال.",
            "  4. نصّب أدوات المحل من ملف " + AppsName + " (" + tools.ToString(CultureInfo.InvariantCulture) + " أداة).",
            string.Empty,
            "شو بالحقيبة:",
            "  Drivers\\Vault    خزنة اليمان (" + kit.VaultPackages.ToString(CultureInfo.InvariantCulture) + " حزمة، كل ملف مختوم ببصمته)",
            "  Drivers, Tools    تعاريف المحل وأدوات ADB/Fastboot",
            "  DriverBackup\\" + kit.DriverBackup + "    نسخة من كل تعاريف الكمبيوتر القديم",
            "  " + AppsName + "    البرامج المنصّبة، وأدوات المحل أولاً");
    }
}
