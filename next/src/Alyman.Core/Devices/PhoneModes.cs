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
}

/// <summary>
/// Names every phone brand and flash mode by USB VID/PID. One table, used by the live
/// device list, the flash-mode watcher and the driver advice.
/// </summary>
public static class PhoneModes
{
    private sealed record Rule(ushort Vid, ushort[]? Pids, PhoneMode Mode);

    private static PhoneMode M(string brand, string mode, DriverFamily f, bool service = false, string hint = "") => new(brand, mode, f, service, hint);

    // Exact PID rules are always tried before the bare VID rule of the same vendor (see Identify).
    private static readonly Rule[] Rules =
    [
        new(0x0E8D, [0x0003], M("MediaTek", "BROM", DriverFamily.MediaTek, true, "وضع الإقلاع الخام")),
        new(0x0E8D, [0x2000], M("MediaTek", "Preloader", DriverFamily.MediaTek, true, "بيضل ثواني قليلة — خلّي الأداة جاهزة قبل التوصيل")),
        new(0x0E8D, [0x2001], M("MediaTek", "DA", DriverFamily.MediaTek, true, "أثناء الفلاش")),
        new(0x0E8D, [0x2006, 0x2007], M("MediaTek", "META", DriverFamily.MediaTek, true, "وضع الصيانة")),
        new(0x0E8D, null, M("MediaTek", "VCOM / ADB", DriverFamily.MediaTek)),

        new(0x05C6, [0x9008], M("Qualcomm", "EDL 9008", DriverFamily.Qualcomm, true, "وضع التفليش الطارئ")),
        new(0x05C6, [0x900E], M("Qualcomm", "Dump 900E", DriverFamily.Qualcomm, true, "الجهاز وقع بخطأ وعم يطلع ذاكرته")),
        new(0x05C6, [0x9091, 0x901D], M("Qualcomm", "Diag", DriverFamily.Qualcomm, true, "منفذ التشخيص")),
        new(0x05C6, null, M("Qualcomm", "Diag / ADB", DriverFamily.Qualcomm)),

        new(0x04E8, [0x685D], M("Samsung", "Download (Odin)", DriverFamily.Samsung, true, "جاهز لـ Odin")),
        new(0x04E8, null, M("Samsung", "MTP / ADB / Modem", DriverFamily.Samsung)),

        new(0x1782, [0x4D00], M("Unisoc/SPD", "Download", DriverFamily.Unisoc, true, "جاهز للفلاش")),
        new(0x1782, null, M("Unisoc/SPD", "", DriverFamily.Unisoc)),

        new(0x18D1, [0xD00D, 0x4EE0], M("Android", "Fastboot", DriverFamily.Adb, true, "وضع البوتلودر")),
        new(0x18D1, [0xD001], M("Android", "ADB Sideload / Recovery", DriverFamily.Adb, true, "وضع الريكفري")),
        new(0x18D1, null, M("Google", "ADB", DriverFamily.Adb)),

        new(0x05AC, [0x1227], M("Apple", "DFU", DriverFamily.Apple, true, "شاشة سودا — جاهز للاستعادة")),
        new(0x05AC, [0x1281], M("Apple", "Recovery", DriverFamily.Apple, true, "شاشة الكابل والكمبيوتر")),
        new(0x05AC, null, M("Apple", "iPhone / iPad", DriverFamily.Apple)),

        new(0x2717, null, M("Xiaomi", "MTP / ADB", DriverFamily.Adb)),
        new(0x12D1, [0x3609], M("Huawei", "Testpoint (USB COM 1.0)", DriverFamily.Huawei, true, "وضع الصيانة لمعالجات Kirin")),
        new(0x12D1, null, M("Huawei", "HDB / MTP", DriverFamily.Huawei)),
        new(0x339B, null, M("Honor", "HDB / MTP", DriverFamily.Huawei)),
        new(0x22D9, null, M("Oppo / Realme", "", DriverFamily.Adb)),
        new(0x2A70, null, M("OnePlus", "", DriverFamily.Adb)),
        new(0x2D95, null, M("Vivo", "", DriverFamily.Adb)),
        new(0x22B8, null, M("Motorola", "", DriverFamily.Adb)),
        new(0x1004, null, M("LG", "", DriverFamily.Adb)),
        new(0x0FCE, null, M("Sony", "", DriverFamily.Adb)),
        new(0x19D2, null, M("ZTE", "", DriverFamily.Adb)),
        new(0x17EF, null, M("Lenovo", "", DriverFamily.Adb)),
        new(0x0BB4, null, M("HTC", "", DriverFamily.Adb)),
        new(0x0B05, null, M("Asus", "", DriverFamily.Adb)),
        new(0x2E04, null, M("Nokia (HMD)", "", DriverFamily.Adb)),
        new(0x0421, null, M("Nokia", "", DriverFamily.Adb)),
        new(0x2A45, null, M("Meizu", "", DriverFamily.Adb)),
        new(0x1BBB, null, M("Alcatel / TCL", "", DriverFamily.Adb)),
        new(0x0FCA, null, M("BlackBerry", "", DriverFamily.Adb)),
        new(0x2AE5, null, M("Fairphone", "", DriverFamily.Adb)),
        new(0x2207, null, M("Rockchip", "Loader / MaskROM", DriverFamily.None, true, "تابلت وأجهزة صينية")),
        new(0x1F3A, null, M("Allwinner", "FEL", DriverFamily.None, true, "تابلت وأجهزة صينية")),
        new(0x1B8E, null, M("Amlogic", "USB Burning", DriverFamily.None, true, "بوكس وتلفزيون أندرويد: وضع التفليش بأداة USB Burning Tool")),
        new(0x2B23, null, M("UsbDk", "(Chimera)", DriverFamily.UsbDk)),
    ];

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
            if (r.Pids is null)
                vendorOnly ??= r.Mode;
            else if (id.Pid is ushort pid && Array.IndexOf(r.Pids, pid) >= 0)
                return r.Mode;
        }
        return vendorOnly;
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
        _ => string.Empty,
    };
}
