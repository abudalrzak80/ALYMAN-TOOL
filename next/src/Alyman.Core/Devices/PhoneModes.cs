using System.Text.RegularExpressions;

namespace Alyman.Core.Devices;

/// <summary>Which driver package a device needs.</summary>
public enum DriverFamily
{
    None,
    Samsung,
    MediaTek,
    Qualcomm,
    Unisoc,
    Adb,
    Huawei,
    Apple,
    Mtp,
    LibUsb,
    UsbDk,
    Rockchip,
}

/// <summary>What a phone is and which state it is in, read from its USB ID alone.</summary>
/// <param name="Brand">Maker or chip vendor, e.g. "MediaTek", "Samsung".</param>
/// <param name="Mode">Technical mode name, e.g. "BROM", "EDL 9008"; empty when only the brand is known.</param>
/// <param name="Family">Driver family the device needs in this mode.</param>
/// <param name="Service">True for flash / boot / service modes (BROM, EDL, Download, Fastboot, DFU...).</param>
/// <param name="HintAr">Short Arabic note for the technician; may be empty.</param>
public sealed record PhoneMode(string Brand, string Mode, DriverFamily Family, bool Service, string HintAr)
{
    public string Label => Mode.Length == 0 ? Brand : Brand + " " + Mode;

    /// <summary>
    /// Set when nobody publishes a Microsoft-signed driver for this mode: the flashing tool that brings its own (it is
    /// found in the tool's folder on this PC once the tool is installed). Empty for every other mode.
    /// </summary>
    public string BroughtBy { get; init; } = string.Empty;
}

/// <summary>
/// Names every phone brand and flash mode by USB VID/PID. One table, used by the live
/// device list, the flash-mode watcher and the driver advice.
/// </summary>
public static partial class PhoneModes
{
    private sealed record Rule(ushort Vid, ushort[]? Pids, PhoneMode Mode)
    {
        /// <summary>Every product number between the two (a chip maker numbers its flash modes by chip: 2207:350A, 350B…).</summary>
        public (ushort From, ushort To)? Range { get; init; }

        public bool Names(ushort pid) => (Pids is not null && Array.IndexOf(Pids, pid) >= 0) || (Range is { } r && pid >= r.From && pid <= r.To);
        public bool WholeVendor => Pids is null && Range is null;
    }

    private static PhoneMode M(string brand, string mode, DriverFamily f, bool service = false, string hint = "") => new(brand, mode, f, service, hint);

    private static PhoneMode NoPublicDriver(PhoneMode m, string tool) => m with { BroughtBy = tool };

    private const string Tablets = "تابلت وأجهزة صينية";

    // Exact PID rules are always tried before the bare VID rule of the same vendor (see Identify).
    private static readonly Rule[] Rules =
    [
        new(0x0E8D, [0x0003], M("MediaTek", "BROM", DriverFamily.MediaTek, true, "وضع الإقلاع الخام")),
        new(0x0E8D, [0x2000, 0x20FF, 0x3000, 0x6000], M("MediaTek", "Preloader", DriverFamily.MediaTek, true, "بيضل ثواني قليلة — خلّي الأداة جاهزة قبل التوصيل")),
        new(0x0E8D, [0x2001], M("MediaTek", "DA", DriverFamily.MediaTek, true, "أثناء الفلاش")),
        new(0x0E8D, [0x2006, 0x2007], M("MediaTek", "META", DriverFamily.MediaTek, true, "وضع الصيانة")),
        new(0x0E8D, null, M("MediaTek", "VCOM / ADB", DriverFamily.MediaTek)),

        new(0x05C6, [0x9008], M("Qualcomm", "EDL 9008", DriverFamily.Qualcomm, true, "وضع التفليش الطارئ")),
        new(0x05C6, [0x900E], M("Qualcomm", "Dump 900E", DriverFamily.Qualcomm, true, "الجهاز وقع بخطأ وعم يطلع ذاكرته")),
        new(0x05C6, [0x9006], M("Qualcomm", "Dump 9006", DriverFamily.Qualcomm, true, "الجهاز وقع بخطأ وعم يطلع ذاكرته متل فلاشة: لا تعمل فورمات")),
        new(0x05C6, [0x9091, 0x901D], M("Qualcomm", "Diag", DriverFamily.Qualcomm, true, "منفذ التشخيص")),
        new(0x05C6, null, M("Qualcomm", "Diag / ADB", DriverFamily.Qualcomm)),

        new(0x04E8, [0x685D], M("Samsung", "Download (Odin)", DriverFamily.Samsung, true, "جاهز لـ Odin")),
        new(0x04E8, [0x1234], NoPublicDriver(M("Samsung", "Exynos USB Boot", DriverFamily.None, true, "المعالج عم يستنّى الإقلاع من الكابل: البوتلودر ما اشتغل"), "أداة إصلاح البوتلودر لمعالجات Exynos")),
        new(0x04E8, null, M("Samsung", "MTP / ADB / Modem", DriverFamily.Samsung)),

        new(0x1782, [0x4D00, 0x4D02], M("Unisoc/SPD", "Download", DriverFamily.Unisoc, true, "جاهز للفلاش")),
        new(0x1782, null, M("Unisoc/SPD", "", DriverFamily.Unisoc)),

        new(0x18D1, [0xD00D, 0x4EE0], M("Android", "Fastboot", DriverFamily.Adb, true, FastbootHint)),
        new(0x18D1, [0xD001], M("Android", "ADB Sideload / Recovery", DriverFamily.Adb, true, "وضع الريكفري")),
        new(0x18D1, [0x4F00], NoPublicDriver(M("Google Pixel", "ROM Recovery", DriverFamily.None, true, "معالج Tensor عم يستنّى الإقلاع من الكابل: البوتلودر ما اشتغل"), "أداة إصلاح Pixel من Google")),
        new(0x18D1, null, M("Google", "ADB", DriverFamily.Adb)),

        // only these numbers are phones and tablets: 05AC is also every Apple keyboard, mouse and webcam
        new(0x05AC, null, M("Apple", "DFU", DriverFamily.Apple, true, "شاشة سودا — جاهز للاستعادة")) { Range = (0x1220, 0x125F) },
        new(0x05AC, null, M("Apple", "Recovery", DriverFamily.Apple, true, "شاشة الكابل والكمبيوتر")) { Range = (0x1280, 0x1283) },
        new(0x05AC, null, M("Apple", "iPhone / iPad", DriverFamily.Apple)) { Range = (0x1290, 0x12FF) },

        new(0x2717, null, M("Xiaomi", "MTP / ADB", DriverFamily.Adb)),
        new(0x12D1, [0x3609], M("Huawei", "Testpoint (USB COM 1.0)", DriverFamily.Huawei, true, "وضع الصيانة لمعالجات Kirin")),
        new(0x12D1, null, M("Huawei", "HDB / MTP", DriverFamily.Huawei)),
        new(0x339B, null, M("Honor", "HDB / MTP", DriverFamily.Huawei)),
        new(0x22D9, [0x0006], M("Oppo / Realme", "Preloader (MediaTek)", DriverFamily.MediaTek, true, "بيضل ثواني قليلة — خلّي الأداة جاهزة قبل التوصيل")),
        new(0x22D9, null, M("Oppo / Realme", "", DriverFamily.Adb)),
        new(0x2A70, null, M("OnePlus", "", DriverFamily.Adb)),
        new(0x2D95, null, M("Vivo", "", DriverFamily.Adb)),
        new(0x22B8, [0x2E80], M("Motorola", "Fastboot", DriverFamily.Adb, true, FastbootHint)),
        new(0x22B8, null, M("Motorola", "", DriverFamily.Adb)),
        new(0x1004, null, M("LG", "", DriverFamily.Adb)),
        new(0x0FCE, [0x0DDE], M("Sony", "Fastboot", DriverFamily.Adb, true, FastbootHint)),
        new(0x0FCE, [0xADDE], NoPublicDriver(M("Sony", "Flash Mode", DriverFamily.None, true, "ضو أخضر — جاهز للفلاش"), "Flashtool أو Newflasher")),
        new(0x0FCE, [0xF200, 0xD1E9, 0xD1E2, 0xD1EC, 0xD1DD], M("Sony", "BROM (MediaTek)", DriverFamily.MediaTek, true, "وضع الإقلاع الخام")),
        new(0x0FCE, [0x9DDE, 0xADE3, 0xADE5, 0xADED], M("Sony", "EDL (Qualcomm)", DriverFamily.Qualcomm, true, "وضع التفليش الطارئ")),
        new(0x0FCE, null, M("Sony", "", DriverFamily.Adb)),
        new(0x19D2, [0x0076], M("ZTE", "Download (Qualcomm)", DriverFamily.Qualcomm, true, "وضع التفليش الطارئ")),
        new(0x19D2, null, M("ZTE", "", DriverFamily.Adb)),
        new(0x17EF, null, M("Lenovo", "", DriverFamily.Adb)),
        new(0x0BB4, [0x0C01, 0x0FFF], M("Android", "Fastboot", DriverFamily.Adb, true, FastbootHint)),      // HTC's numbers, used by many other brands
        new(0x0BB4, null, M("HTC", "", DriverFamily.Adb)),
        new(0x0B05, [0x4DAF], M("Asus", "Fastboot", DriverFamily.Adb, true, FastbootHint)),
        new(0x0B05, null, M("Asus", "", DriverFamily.Adb)),
        new(0x2E04, null, M("Nokia (HMD)", "", DriverFamily.Adb)),
        new(0x0421, null, M("Nokia", "", DriverFamily.Adb)),
        new(0x2A45, null, M("Meizu", "", DriverFamily.Adb)),
        new(0x1BBB, null, M("Alcatel / TCL", "", DriverFamily.Adb)),
        new(0x0FCA, null, M("BlackBerry", "", DriverFamily.Adb)),
        new(0x2AE5, null, M("Fairphone", "", DriverFamily.Adb)),

        // makers of phones and tablets only (a maker that also sells keyboards or webcams under the same number is not
        // here: its phones are recognised by Android's own USB class, see the other Identify)
        new(0x109B, null, M("Hisense", "", DriverFamily.Adb)),
        new(0x2A96, null, M("Micromax", "", DriverFamily.Adb)),
        new(0x24E3, null, M("K-Touch", "", DriverFamily.Adb)),
        new(0x2B0E, null, M("LeEco", "", DriverFamily.Adb)),
        new(0x2E17, null, M("Essential", "", DriverFamily.Adb)),
        new(0x2916, null, M("Yota", "", DriverFamily.Adb)),
        new(0x2C3F, null, M("Nextbit", "", DriverFamily.Adb)),
        new(0x1EBF, null, M("YU", "", DriverFamily.Adb)),
        new(0x2B4C, null, M("ZUK", "", DriverFamily.Adb)),
        new(0x2970, null, M("Wileyfox", "", DriverFamily.Adb)),
        new(0x2A47, null, M("BQ", "", DriverFamily.Adb)),
        new(0x10A9, null, M("Pantech", "", DriverFamily.Adb)),
        new(0x1D9C, null, M("Sonim", "", DriverFamily.Adb)),
        new(0x3360, null, M("SHIFT", "", DriverFamily.Adb)),
        new(0x271D, null, M("IUNI", "", DriverFamily.Adb)),
        new(0x1949, null, M("Amazon", "", DriverFamily.Adb)),

        new(0x2207, null, M("Rockchip", "Loader / MaskROM", DriverFamily.Rockchip, true, Tablets)) { Range = (0x0600, 0x3FFF) },
        new(0x2207, null, M("Rockchip", "MTP / ADB", DriverFamily.Adb)),
        new(0x1F3A, [0xEFE8], NoPublicDriver(M("Allwinner", "FEL", DriverFamily.None, true, Tablets), "PhoenixSuit")),
        new(0x1F3A, [0x1010], M("Allwinner", "Fastboot", DriverFamily.Adb, true, FastbootHint)),
        new(0x1F3A, null, M("Allwinner", "MTP / ADB", DriverFamily.Adb)),
        new(0x1B8E, [0xC003, 0xC004], NoPublicDriver(M("Amlogic", "USB Burning", DriverFamily.None, true, "بوكس وتلفزيون أندرويد: وضع التفليش بأداة USB Burning Tool"), "Amlogic USB Burning Tool")),
        new(0x1B8E, null, M("Amlogic", "", DriverFamily.Adb)),
        new(0x2B23, null, M("UsbDk", "(Chimera)", DriverFamily.UsbDk)),
    ];

    private const string FastbootHint = "وضع البوتلودر";

    /// <summary>
    /// Network and Bluetooth adapters, docks and laptop chips under a phone maker's number (from the drivers' own INF
    /// files): MediaTek's Wi-Fi and Bluetooth chips, the adapters of Asus, Lenovo, Samsung… They are parts of the PC, never phones.
    /// </summary>
    private static readonly Dictionary<ushort, HashSet<ushort>> PcAdapters = new()
    {
        [0x0E8D] =
        [
            0x0608, 0x0616, 0x0717, 0x0738, 0x1EDE, 0x223C, 0x6639, 0x7610, 0x7612, 0x7630, 0x7632, 0x7650, 0x7663, 0x7900, 0x7902, 0x7920, 0x7922, 0x7925, 0x7927, 0x7928,
            0x7935, 0x7961, 0x8C37, 0x8C38, 0xA608, 0xC608, 0xC616, 0xD616, 0xE020, 0xE025, 0xE028, 0xE02D, 0xE0CD, 0xE0D7, 0xE0D8, 0xE0D9, 0xE0FA, 0xE111, 0xE616,
        ],
        [0x0B05] =
        [
            0x166A, 0x1723, 0x1724, 0x1731, 0x1732, 0x1742, 0x1760, 0x1761, 0x1784, 0x1786, 0x1790, 0x1791, 0x179D, 0x17A7, 0x17AB, 0x17AD, 0x17B5, 0x17BA, 0x17BC, 0x17C0,
            0x17CB, 0x17CF, 0x17D1, 0x17D2, 0x17DB, 0x17DC, 0x17E8, 0x17EB, 0x180A, 0x180B, 0x1817, 0x181D, 0x1825, 0x182B, 0x1833, 0x1841, 0x184C, 0x1852, 0x1853, 0x185C,
            0x1865, 0x1868, 0x1870, 0x1874, 0x18D1, 0x18E9, 0x18EA, 0x18EB, 0x18EF, 0x18F0, 0x18F1, 0x1976, 0x1997, 0x19FB, 0x1A0A, 0x1AED, 0x1BCF, 0x65F1,
        ],
        [0x17EF] =
        [
            0x304B, 0x304F, 0x3052, 0x3054, 0x3057, 0x3062, 0x3065, 0x3069, 0x3082, 0x3083, 0x3098, 0x309B, 0x309C, 0x309D, 0x30FA,
            0x7203, 0x7205, 0x720A, 0x720C, 0x7214, 0x721E, 0x8153, 0xA359, 0xA387, 0xA3C1,
        ],
        [0x04E8] = [0x2018, 0x20E8, 0x4471, 0xA100, 0xA101],
        [0x0421] = [0x772A],
        [0x0BB4] = [0x0306],
        [0x1949] = [0x1300],
        [0x2717] = [0x0011],
    };

    /// <summary>These two make far more adapters than any list names.</summary>
    private static readonly HashSet<ushort> AlsoPcMakers = [0x0B05, 0x17EF];

    private static readonly PhoneMode UsbDk = Rules[^1].Mode;

    /// <summary>All vendor IDs the table knows, for filtering device lists.</summary>
    public static IReadOnlySet<ushort> KnownVids { get; } = Rules.Select(r => r.Vid).ToHashSet();

    public static PhoneMode? Identify(string? instanceId)
    {
        if (instanceId is not null && instanceId.Contains("USBDK", StringComparison.OrdinalIgnoreCase))
            return UsbDk;
        var id = UsbId.TryParse(instanceId);
        return id is null ? null : Identify(id);
    }

    public static PhoneMode? Identify(UsbId id)
    {
        ArgumentNullException.ThrowIfNull(id);
        PhoneMode? vendorOnly = null;
        foreach (var r in Rules)
        {
            if (r.Vid != id.Vid)
                continue;
            if (r.WholeVendor)
                vendorOnly ??= r.Mode;
            else if (id.Pid is ushort pid && r.Names(pid))
                return r.Mode;
        }
        return id.Pid is ushort p && PcAdapters.TryGetValue(id.Vid, out var adapters) && adapters.Contains(p) ? null : vendorOnly;
    }

    /// <summary>What no phone is: sound, keyboard or mouse, printer, hub, smart card, camera, Bluetooth radio.</summary>
    [GeneratedRegex(@"^USB\\(?:Dev)?Class_(?:0[1379BE](?:&|$)|E0&SubClass_01&Prot_0[14]$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PcClass();

    /// <summary>
    /// The number is a phone maker's, but the device itself says that it is a part of the PC. An adapter has one single
    /// function of its own kind (Class_FF); a phone that has only one says ADB, Fastboot or MTP.
    /// </summary>
    private static bool IsPcPart(string instanceId, IEnumerable<string> ids)
    {
        bool whole = !instanceId.Contains("&MI_", StringComparison.OrdinalIgnoreCase);
        bool also = whole && UsbId.TryParse(instanceId) is { } id && AlsoPcMakers.Contains(id.Vid);
        return ids.Any(i => i is not null && (PcClass().IsMatch(i) || (also && i.Equals(@"USB\Class_FF", StringComparison.OrdinalIgnoreCase))));
    }

    [GeneratedRegex(@"\\Class_FF&SubClass_42&Prot_0([13])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AndroidClass();

    [GeneratedRegex(@"[,(]|\s+(?:Inc|Corp|Co|Ltd|LLC|GmbH|Technology|Technologies|International|Electronics|Computer)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CompanyTail();

    /// <summary>
    /// As the other one, plus what the device says about itself: ADB and Fastboot are Android's own USB class and
    /// MS_COMP_MTP is Microsoft's name for file transfer, the same on every phone ever made. So a phone of a brand
    /// nobody listed is still recognised, and Fastboot is named on brands that use their own number for it. A phone maker's
    /// keyboard, dock or network adapter is none.
    /// </summary>
    /// <param name="ids">The device's hardware and compatible IDs.</param>
    public static PhoneMode? Identify(string? instanceId, IEnumerable<string>? ids)
    {
        var known = Identify(instanceId);
        if (ids is null || known is { Service: true } || known?.Family == DriverFamily.UsbDk
            || instanceId is null || !instanceId.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase)) return known;
        bool adb = false, mtp = false;
        foreach (var id in ids)
        {
            if (AndroidClass().Match(id ?? string.Empty) is { Success: true } m)
            {
                if (m.Groups[1].Value == "3") return new PhoneMode(known?.Brand ?? BrandOf(instanceId), "Fastboot", DriverFamily.Adb, true, FastbootHint);
                adb = true;
            }
            else mtp |= id is not null && id.Contains("MS_COMP_MTP", StringComparison.OrdinalIgnoreCase);
        }
        if (known is not null) return adb || mtp || !IsPcPart(instanceId, ids) ? known : null;
        return adb ? new PhoneMode(BrandOf(instanceId), "ADB", DriverFamily.Adb, false, string.Empty)
            : mtp ? new PhoneMode(BrandOf(instanceId), "MTP", DriverFamily.Mtp, false, string.Empty) : null;
    }

    /// <summary>"Acer" from the public list of USB makers ("Acer, Inc."), else "Android".</summary>
    private static string BrandOf(string instanceId)
    {
        string name = UsbId.TryParse(instanceId) is { } id ? UsbIds.Default.Vendor(id.Vid) ?? string.Empty : string.Empty;
        if (CompanyTail().Match(name) is { Success: true, Index: > 0 } cut) name = name[..cut.Index];
        name = name.Trim();
        return name.Length is >= 2 and <= 24 ? name : "Android";
    }

    /// <summary>The driver a technician should install for a mode (Arabic-friendly name).</summary>
    public static string DriverHint(DriverFamily f) => f switch
    {
        DriverFamily.MediaTek => "MediaTek VCOM",
        DriverFamily.Qualcomm => "Qualcomm 9008 / Diag",
        DriverFamily.Samsung => "Samsung USB",
        DriverFamily.Unisoc => "Unisoc / SPD",
        DriverFamily.Adb => "ADB العام (Google/Universal)",
        DriverFamily.Huawei => "Huawei / Honor HDB",
        DriverFamily.Apple => "Apple Mobile Device",
        DriverFamily.Rockchip => "Rockusb",
        _ => string.Empty,
    };
}
