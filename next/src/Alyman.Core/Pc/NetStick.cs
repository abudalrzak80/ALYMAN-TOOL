using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Alyman.Core.Drivers;

namespace Alyman.Core.Pc;

/// <summary>One network driver of Microsoft's drivers library that goes on the stick: this exact file and no other.</summary>
/// <param name="UpdateId">Its number in the library.</param>
/// <param name="Sha256">The fingerprint of the file that was examined.</param>
public sealed record NetPackage(string UpdateId, string Name, string Version, long Bytes, string Sha256, Uri Url)
{
    public string Folder => NetStick.FolderFor(Name, Version, UpdateId);
}

/// <summary>A file of the stick as it was written.</summary>
public sealed record StickFile(string Path, long Size, string Sha256);

/// <param name="Extra">Fetched for one customer's card that the stick did not have; kept from then on.</param>
public sealed record StickPackage(string UpdateId, string Name, string Version, string Folder, bool Extra, IReadOnlyList<StickFile> Files);

/// <summary>What is on the stick; written beside the program on it.</summary>
public sealed record StickManifest(int Format, DateTime Made, string AppVersion, string ExeSha256, IReadOnlyList<StickPackage> Packages);

/// <summary>A network card met at a customer's that the stick had no driver for. Nothing about the PC or its owner.</summary>
/// <param name="Tried">The stick had drivers for it and none of them worked: only another one helps.</param>
public sealed record StickNeed(string Name, int Build, IReadOnlyList<string> Ids, DateTime At, bool Tried = false);

/// <summary>
/// The network stick: a USB stick for a PC that was just formatted and has no internet, because Windows has no driver for
/// its network card. The shop's PC writes it (this program, the drivers of nearly every network card, a list); on the
/// customer's PC the program started from it opens one small window, gives the card its driver and leaves nothing behind.
/// </summary>
public static partial class NetStick
{
    public const string FolderName = "ALYMAN-NET";
    public const string ManifestName = "alyman-net.json";
    public const string NeededName = "needed.json";
    public const string ReadmeName = "READ-ME.txt";
    public const string DriversName = "drivers";
    public const string LogsName = "logs";
    public const string ExeName = "ALYMAN.exe";

    /// <summary>Room left free on the stick.</summary>
    public const long Margin = 64L << 20;

    private const int MaxNeeds = 30, MaxIds = 24;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    // ---------- names ----------

    [GeneratedRegex(@"[^A-Za-z0-9.]+", RegexOptions.CultureInvariant)]
    private static partial Regex NotPlain();

    /// <summary>"Realtek-LAN_10.72.524.2024_758485ed": readable in Windows' own "browse for a driver", and one per package.</summary>
    public static string FolderFor(string name, string version, string updateId)
    {
        ArgumentNullException.ThrowIfNull(updateId);
        static string Plain(string s) => NotPlain().Replace(s ?? string.Empty, "-").Trim('-', '.');
        string n = Plain(name);
        if (n.Length > 40) n = n[..40].Trim('-', '.');
        return (n.Length > 0 ? n : "Net") + "_" + (Plain(version) is { Length: > 0 } v ? v : "0") + "_" + Plain(updateId)[..Math.Min(8, Plain(updateId).Length)].ToLowerInvariant();
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{2,120}$", RegexOptions.CultureInvariant)]
    private static partial Regex Folder();

    /// <summary>A folder name of ours: one folder, no way out of it. The list comes from a stick that has been in other PCs.</summary>
    public static bool IsFolder(string? name) => name is not null && Folder().IsMatch(name) && !name.Contains("..", StringComparison.Ordinal);

    /// <summary>A path inside a package's folder: relative, no way out.</summary>
    public static bool IsInside(string? path) =>
        path is { Length: > 0 and < 200 } && path[0] is not ('/' or '\\') && !path.Contains(':', StringComparison.Ordinal)
        && path.Split('/', '\\').All(p => p.Length > 0 && p.Trim('.', ' ').Length > 0);

    // ---------- the list ----------

    public static string Write(StickManifest m) => JsonSerializer.Serialize(m, Json);

    /// <summary>Null when it is not ours or was changed into something it cannot be.</summary>
    public static StickManifest? Read(string? json)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(json) || JsonSerializer.Deserialize<StickManifest>(json, Json) is not { Format: 1 } m) return null;
            var packages = (m.Packages ?? []).Where(p => p is { UpdateId: not null, Name: not null, Version: not null, Files: not null } && IsFolder(p.Folder)
                && p.Files.All(f => f is { Sha256: not null } && IsInside(f.Path))).ToList();
            return m with { AppVersion = m.AppVersion ?? string.Empty, ExeSha256 = m.ExeSha256 ?? string.Empty, Packages = packages };
        }
        catch (Exception e) when (e is JsonException or NotSupportedException) { return null; }
    }

    [GeneratedRegex(@"^(?:PCI\\VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4}|USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4})[A-Z0-9_&]{0,80}$", RegexOptions.CultureInvariant)]
    private static partial Regex CardId();

    /// <summary>This very card's IDs (PCI VEN/DEV, USB VID/PID), not those a whole kind of device shares, in Windows' order.</summary>
    public static IReadOnlyList<string> CardIds(IEnumerable<string> ids) =>
        (ids ?? []).Where(i => i is not null).Select(i => i.Trim().ToUpperInvariant()).Where(i => CardId().IsMatch(i)).Distinct(StringComparer.Ordinal).ToList();

    public static IReadOnlyList<StickNeed> ReadNeeds(string? json)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(json)) return [];
            var list = JsonSerializer.Deserialize<List<StickNeed?>>(json, Json) ?? [];
            return list.OfType<StickNeed>().Select(n => n with { Name = Short(n.Name), Ids = CardIds(n.Ids).Take(MaxIds).ToList() })
                .Where(n => n.Ids.Count > 0 && n.Build is >= 10240 and < 100_000).TakeLast(MaxNeeds).ToList();
        }
        catch (Exception e) when (e is JsonException or NotSupportedException) { return []; }
    }

    public static string WriteNeeds(IEnumerable<StickNeed> needs) => JsonSerializer.Serialize(needs, Json);

    /// <summary>The list with one more card on it; the same card on the same Windows is there once, as last seen.</summary>
    public static IReadOnlyList<StickNeed> AddNeed(IReadOnlyList<StickNeed> needs, StickNeed need)
    {
        ArgumentNullException.ThrowIfNull(needs);
        ArgumentNullException.ThrowIfNull(need);
        var mine = need with { Name = Short(need.Name), Ids = CardIds(need.Ids).Take(MaxIds).ToList() };
        if (mine.Ids.Count == 0) return needs;
        return needs.Where(n => !(n.Build == mine.Build && n.Ids.Count > 0 && n.Ids[0] == mine.Ids[0])).Append(mine).TakeLast(MaxNeeds).ToList();
    }

    private static string Short(string? s)
    {
        string t = new((s ?? string.Empty).Where(c => !char.IsControl(c)).ToArray());
        return t.Length > 80 ? t[..80] : t;
    }

    /// <summary>The card as a part without a driver, to look it up in the library.</summary>
    public static PcPart PartFor(StickNeed need)
    {
        ArgumentNullException.ThrowIfNull(need);
        return new PcPart(need.Ids[0] + "\\NEEDED", need.Name, string.Empty, string.Empty, need.Ids, 28, string.Empty, string.Empty, string.Empty, null, string.Empty);
    }

    // ---------- the files ----------

    private static readonly string[] Programs = [".exe", ".msi", ".com", ".scr", ".cmd", ".bat", ".ps1", ".vbs", ".js", ".lnk"];

    private static readonly string[] LoadedAlong = [".dll", ".manifest", ".config", ".local", ".inf", ".sys"];

    /// <summary>
    /// Whether a file of a package goes on the stick. Some packages bring the maker's own setup program along; a program is
    /// only taken when the driver's INF itself names it.
    /// </summary>
    public static bool Belongs(string fileName, IEnumerable<string> infTexts)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        return !Programs.Contains(System.IO.Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase)
            || (infTexts ?? []).Any(t => t.Contains(fileName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A file beside the program that is not ours and that Windows would load or run with it: how a virus on a customer's PC
    /// travels to the next one without touching the program.
    /// </summary>
    public static bool IsStranger(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        string ext = System.IO.Path.GetExtension(fileName);
        return !fileName.Equals(ExeName, StringComparison.OrdinalIgnoreCase)
            && (Programs.Contains(ext, StringComparer.OrdinalIgnoreCase) || LoadedAlong.Contains(ext, StringComparer.OrdinalIgnoreCase));
    }

    // ---------- the cards ----------

    /// <summary>Who makes network cards, by PCI and USB vendor number.</summary>
    private static readonly Dictionary<string, string> Makers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["VEN_10EC"] = "Realtek", ["VEN_8086"] = "Intel", ["VEN_168C"] = "Qualcomm Atheros", ["VEN_17CB"] = "Qualcomm", ["VEN_14E4"] = "Broadcom", ["VEN_14C3"] = "MediaTek",
        ["VEN_1814"] = "Ralink", ["VEN_11AB"] = "Marvell", ["VEN_1969"] = "Qualcomm Atheros", ["VEN_1D6A"] = "Marvell AQtion", ["VEN_197B"] = "JMicron", ["VEN_1106"] = "VIA",
        ["VEN_10DE"] = "NVIDIA", ["VEN_1FC9"] = "Tehuti", ["VEN_1022"] = "AMD",
        ["VID_0BDA"] = "Realtek", ["VID_2357"] = "TP-Link", ["VID_35BC"] = "TP-Link", ["VID_148F"] = "Ralink", ["VID_0E8D"] = "MediaTek", ["VID_0CF3"] = "Qualcomm Atheros", ["VID_0B95"] = "ASIX",
        ["VID_2001"] = "D-Link", ["VID_07D1"] = "D-Link", ["VID_0846"] = "NETGEAR", ["VID_0B05"] = "ASUS", ["VID_0411"] = "Buffalo", ["VID_7392"] = "Edimax", ["VID_17EF"] = "Lenovo", ["VID_045E"] = "Microsoft",
        ["VID_13B1"] = "Linksys", ["VID_A69C"] = "AICSemi", ["VID_368B"] = "AICSemi", ["VID_0424"] = "Microchip", ["VID_9710"] = "MosChip", ["VID_0A46"] = "Davicom", ["VID_0FE6"] = "ICS", ["VID_1A86"] = "WCH",
        ["VID_04B4"] = "Cypress", ["VID_20F4"] = "TRENDnet", ["VID_2604"] = "Tenda", ["VID_3574"] = "Realtek", ["VID_0A5C"] = "Broadcom", ["VID_0489"] = "Foxconn", ["VID_13D3"] = "AzureWave",
    };

    [GeneratedRegex(@"\\((?:VEN|VID)_[0-9A-F]{4})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Vendor();

    [GeneratedRegex(@"^PCI\\.*\bCC_02(?<sub>[0-9A-F]{2})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex NetClass();

    /// <summary>The maker, from the number the card itself gives; empty when it is none that makes network cards.</summary>
    public static string MakerOf(IEnumerable<string> ids)
    {
        foreach (var i in ids ?? [])
            if (Vendor().Match(i ?? string.Empty) is { Success: true } m) return Makers.GetValueOrDefault(m.Groups[1].Value, string.Empty);
        return string.Empty;
    }

    /// <summary>
    /// A network card that Windows gave no driver to. A PCI card says what kind it is; a USB one without a driver says
    /// only who made it, so there every maker of network adapters counts.
    /// </summary>
    public static bool LooksLikeNetwork(PcPart p)
    {
        ArgumentNullException.ThrowIfNull(p);
        if (p.Class.Equals("Net", StringComparison.OrdinalIgnoreCase)) return true;
        if (p.Ids.Any(i => NetClass().IsMatch(i))) return true;
        return p.InstanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase) && p.Class.Length == 0 && MakerOf(p.Ids).Length > 0;
    }

    /// <summary>True for a wireless card, false for a wired one, null when the card does not say.</summary>
    public static bool? IsWireless(PcPart p)
    {
        ArgumentNullException.ThrowIfNull(p);
        foreach (var i in p.Ids)
            if (NetClass().Match(i) is { Success: true } m) return m.Groups["sub"].Value switch { "80" => true, "00" => false, _ => null };
        return null;
    }

    /// <summary>
    /// How exactly the INF names this card for this Windows: 0 is the card's most exact ID, null means it is not for it.
    /// The IDs a whole kind of device shares do not count.
    /// </summary>
    public static int? Rank(IReadOnlySet<string> infIds, PcPart p)
    {
        ArgumentNullException.ThrowIfNull(infIds);
        ArgumentNullException.ThrowIfNull(p);
        var mine = CardIds(p.Ids);
        for (int i = 0; i < mine.Count; i++) if (infIds.Contains(mine[i])) return i;
        return null;
    }

    [GeneratedRegex(@"^[ \t]*DriverVer[ \t]*=[ \t]*(?<m>\d{1,2})/(?<d>\d{1,2})/(?<y>\d{4})(?:[ \t]*,[ \t]*(?<v>[0-9.]+))?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex DriverVer();

    /// <summary>The date and version the INF gives its driver; the version as Windows writes it, "10.080.50.0407" being 10.80.50.407.</summary>
    public static (DateTime Date, string Version) DriverVersion(string infText)
    {
        var m = DriverVer().Match(infText ?? string.Empty);
        if (!m.Success) return (DateTime.MinValue, string.Empty);
        int N(string g) => int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);
        string version = string.Join('.', m.Groups["v"].Value.Split('.', StringSplitOptions.RemoveEmptyEntries).Select(n => n.TrimStart('0') is { Length: > 0 } t ? t : "0"));
        try { return (new DateTime(N("y"), N("m"), N("d"), 0, 0, 0, DateTimeKind.Unspecified), version); }
        catch (ArgumentOutOfRangeException) { return (DateTime.MinValue, version); }
    }

    /// <summary>A USB Wi-Fi adapter that still shows itself as a CD with its driver on it: it becomes a network card once that "CD" is ejected.</summary>
    public static bool IsDriverCd(PcPart p)
    {
        ArgumentNullException.ThrowIfNull(p);
        return p.Ids.Any(i => i.StartsWith(@"USB\VID_0BDA&PID_1A2B", StringComparison.OrdinalIgnoreCase) || i.StartsWith(@"USB\VID_A69C&PID_572", StringComparison.OrdinalIgnoreCase)
            || i.StartsWith(@"USB\VID_0E8D&PID_2870", StringComparison.OrdinalIgnoreCase) || i.StartsWith(@"USB\VID_148F&PID_2878", StringComparison.OrdinalIgnoreCase));
    }

    // ---------- text ----------

    /// <summary>"كرت شبكة واحد", "كرتين شبكة", "5 كروت شبكة".</summary>
    public static string Cards(int n) => n switch
    {
        1 => "كرت شبكة واحد",
        2 => "كرتين شبكة",
        >= 3 and <= 10 => n.ToString(CultureInfo.InvariantCulture) + " كروت شبكة",
        _ => n.ToString(CultureInfo.InvariantCulture) + " كرت شبكة",
    };

    /// <summary>The one line that says how this PC's network is and what to do next.</summary>
    /// <param name="ready">Cards without a driver that the stick has one for.</param>
    /// <param name="lost">Cards without a driver that the stick has none for.</param>
    /// <param name="done">The rest of the PC has its drivers already.</param>
    public static string Headline(int ready, int lost, int working, int off, bool online, bool done = false)
    {
        if (ready > 0) return "لقيت " + Cards(ready) + " بلا تعريف، وتعريفه عالفلاشة. اكبس «عرّف كل شي»";
        if (online && done && lost == 0) return "كل شي معرّف. هالكمبيوتر جاهز ✔";
        if (online) return "الإنترنت شغّال. اكبس «عرّف كل شي» وبيجيب تعريف كل القطع من مايكروسوفت";
        if (working > 0) return "كرت الشبكة شغّال. اكبس «عرّف كل شي» واشبك عالواي فاي أو وصّل كبل النت";
        if (lost > 0) return "لقيت " + Cards(lost) + " بس تعريفه مو عالفلاشة. سجّلته عليها: جدّدها من كمبيوتر المحل وبيجي تعريفه";
        if (off > 0) return "كرت الشبكة مطفي من مدير الأجهزة: كبسة يمين عليه ← Enable device";
        return "ما لقيت ولا كرت شبكة. إذا الواي فاي وصلة USB، وصّلها واكبس «افحص من جديد»";
    }

    public static string Readme(StickManifest m)
    {
        ArgumentNullException.ThrowIfNull(m);
        return string.Join("\r\n",
            "فلاشة تعاريف الشبكة - اليمان للاتصالات",
            "التاريخ: " + m.Made.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "  ·  ALYMAN " + m.AppVersion + "  ·  " + m.Packages.Count.ToString(CultureInfo.InvariantCulture) + " حزمة تعاريف",
            string.Empty,
            "لكمبيوتر تفرمت وما عليه إنترنت (ويندوز 10 أو 11، 64 بت):",
            "  1. وصّل الفلاشة وافتح " + ExeName + " من هالمجلد.",
            "  2. اكبس «عرّف كل شي».",
            "  3. إذا الكرت واي فاي بتنفتح الشبكات لحالها: اشبك، وباقي التعاريف بتكمّل لحالها.",
            string.Empty,
            "إذا البرنامج ما اشتغل على هالكمبيوتر:",
            "  مدير الأجهزة ← كبسة يمين على كرت الشبكة ← Update driver ← Browse my computer for drivers",
            "  واختار مجلد " + DriversName + " من الفلاشة، وخلّي Include subfolders محددة.",
            string.Empty,
            "إذا الكرت مو موجود بالفلاشة:",
            "  البرنامج بيسجّله لحاله بملف " + NeededName + ". رجّع الفلاشة لكمبيوتر المحل وجدّدها من ALYMAN: بيجيبه من مكتبة مايكروسوفت.",
            "  وللعجلة: وصّل جوال أندرويد بالكبل وشغّل «ربط USB» (USB tethering): بيعطي إنترنت بلا تعريف.",
            string.Empty,
            "كل التعاريف من مكتبة مايكروسوفت وموقّعة منها. ما في ولا ملف من موقع تاني.",
            string.Empty);
    }
}
