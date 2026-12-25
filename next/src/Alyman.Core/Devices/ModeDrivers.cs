using System.Text.RegularExpressions;

namespace Alyman.Core.Devices;

/// <summary>One mode a phone (or a service cable) can show up in, by the hardware ID it reports there.</summary>
public sealed record ModeEntry(string Pack, string Label, string HardwareId);

/// <summary>The modes of one chip maker or brand.</summary>
public sealed record ModePack(string Key, string Name, IReadOnlyList<ModeEntry> Modes);

/// <summary>
/// Every phone mode worth having a driver for ahead of time (ported from v10 "ALL PHONE MODES", plus the
/// serial chips service boxes and UART cables use). A phone in BROM or EDL is gone again in seconds: when the
/// driver is already in the Windows driver store it binds the moment the mode appears.
/// </summary>
public static class ModeDrivers
{
    private static ModePack P(string key, string name, params (string Label, string Id)[] modes) =>
        new(key, name, modes.Select(m => new ModeEntry(key, m.Label, m.Id)).ToList());

    public static IReadOnlyList<ModePack> Packs { get; } =
    [
        P("mtk", "MediaTek",
            ("Preloader", @"USB\VID_0E8D&PID_2000"),
            ("BROM", @"USB\VID_0E8D&PID_0003"),
            ("DA (أثناء الفلاش)", @"USB\VID_0E8D&PID_2001"),
            ("META", @"USB\VID_0E8D&PID_2007"),
            ("META / ADB مركّب", @"USB\VID_0E8D&PID_2006&MI_02"),
            ("ELT / Modem log", @"USB\VID_0E8D&PID_200A&MI_02")),
        P("qc", "Qualcomm",
            ("EDL 9008", @"USB\VID_05C6&PID_9008"),
            ("Diag 9091", @"USB\VID_05C6&PID_9091"),
            ("Diag 901D", @"USB\VID_05C6&PID_901D"),
            ("Sahara 900E (Dump)", @"USB\VID_05C6&PID_900E")),
        P("spd", "Unisoc / SPD",
            ("Download", @"USB\VID_1782&PID_4D00"),
            ("Diag", @"USB\VID_1782&PID_4D01&MI_01")),
        P("samsung", "Samsung",
            ("Download / Odin", @"USB\VID_04E8&PID_685D"),
            ("Modem / ADB / MTP", @"USB\VID_04E8&PID_6860")),
        P("huawei", "Huawei / Honor",
            ("Kirin testpoint (USB COM 1.0)", @"USB\VID_12D1&PID_3609"),
            ("HDB / Fastboot", @"USB\VID_12D1&PID_107E"),
            ("Fastboot", @"USB\VID_12D1&PID_1057"),
            ("Honor (كل الأوضاع)", @"USB\VID_339B")),
        P("adb", "ADB / Fastboot (كل الماركات)",
            ("ADB", @"USB\VID_18D1&PID_4EE7"),
            ("Fastboot", @"USB\VID_18D1&PID_4EE0"),
            ("Fastboot (Xiaomi وغيرها)", @"USB\VID_18D1&PID_D00D"),
            ("Sideload / Recovery", @"USB\VID_18D1&PID_D001")),
        P("apple", "Apple (iPhone / iPad)",
            ("DFU", @"USB\VID_05AC&PID_1227"),
            ("Recovery", @"USB\VID_05AC&PID_1281"),
            ("iPhone شغّال", @"USB\VID_05AC&PID_12A8")),
        P("rk", "Rockchip (تابلت وبوكس)",
            ("RK3588", @"USB\VID_2207&PID_350B"),
            ("RK3566 / RK3568", @"USB\VID_2207&PID_350A"),
            ("RK3528", @"USB\VID_2207&PID_350C"),
            ("RK3562", @"USB\VID_2207&PID_350D"),
            ("RK3576", @"USB\VID_2207&PID_350E"),
            ("RK3399", @"USB\VID_2207&PID_330C"),
            ("RK3326 / PX30", @"USB\VID_2207&PID_330D"),
            ("RK3368", @"USB\VID_2207&PID_330A"),
            ("RK3328", @"USB\VID_2207&PID_320C"),
            ("RK3288", @"USB\VID_2207&PID_320A"),
            ("RK3228 / RK3229", @"USB\VID_2207&PID_320B"),
            ("RK3126 / RK3128", @"USB\VID_2207&PID_310C"),
            ("RK3188", @"USB\VID_2207&PID_310B")),
        P("uart", "كابلات وعلب السيريال",
            ("CH340 / CH341", @"USB\VID_1A86&PID_7523"),
            ("CH341 (سيريال)", @"USB\VID_1A86&PID_5523"),
            ("CH343", @"USB\VID_1A86&PID_55D3"),
            ("CH9102", @"USB\VID_1A86&PID_55D4"),
            ("Silicon Labs CP210x", @"USB\VID_10C4&PID_EA60"),
            ("Silicon Labs CP2105", @"USB\VID_10C4&PID_EA70"),
            ("FTDI", @"USB\VID_0403&PID_6001"),
            ("FTDI FT2232", @"USB\VID_0403&PID_6010"),
            ("FTDI FT232H", @"USB\VID_0403&PID_6014"),
            ("FTDI FT231X", @"USB\VID_0403&PID_6015"),
            ("Prolific PL2303", @"USB\VID_067B&PID_2303")),
    ];

    public static ModePack? Find(string? key) => Packs.FirstOrDefault(p => p.Key.Equals(key, StringComparison.Ordinal));

    public static IEnumerable<ModeEntry> All => Packs.SelectMany(p => p.Modes);
}

/// <summary>
/// The real model a phone reports in its USB descriptor (iProduct, e.g. "RMX3941"), in every mode and even with
/// the screen locked. Windows shows the driver's generic name instead ("MTP USB Device", "Android").
/// </summary>
public static partial class PhoneNames
{
    [GeneratedRegex(@"^(?:MTP USB Device|MTP Device|MTP|Android|Android Composite ADB Interface|Android ADB Interface|Android Bootloader Interface|ADB Interface|USB Composite Device|USB Serial Device.*|USB Mass Storage Device|Portable Device|Unknown Device.*|USB Input Device|USB Device|Gadget Serial|SAMSUNG[ _]Android|.*\bVCOM\b.*|.*PreLoader.*|.*Qualcomm HS-USB.*|.*SPRD.*|.*SAMSUNG Mobile USB.*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Generic();

    /// <summary>The model to show, or empty when the descriptor says nothing more than Windows already does.</summary>
    public static string Model(string? busReported, string? friendly)
    {
        string bus = (busReported ?? string.Empty).Trim();
        string fr = (friendly ?? string.Empty).Trim();
        if (bus.Length < 2 || bus.Length > 64 || Generic().IsMatch(bus) || bus.Equals(fr, StringComparison.OrdinalIgnoreCase)) return string.Empty;
        if (bus.Any(c => char.IsControl(c))) return string.Empty;
        return bus;
    }
}
