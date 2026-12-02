using System.Text.RegularExpressions;

namespace Alyman.Core.Drivers;

/// <summary>What the driver-health check needs to know about one Windows PC.</summary>
/// <param name="Packages">Third-party driver packages (pnputil /enum-drivers).</param>
/// <param name="Services">Installed Windows services: name -> status text ("Running", "Stopped"...).</param>
/// <param name="MtpInfPresent">%SystemRoot%\INF\wpdmtp.inf exists.</param>
/// <param name="WpdClassFilters">UpperFilters/LowerFilters values on the WPD device class (should be none).</param>
public sealed record DriverStoreSnapshot(
    IReadOnlyList<DriverPackage> Packages,
    IReadOnlyDictionary<string, string> Services,
    bool MtpInfPresent,
    IReadOnlyList<string> WpdClassFilters);

/// <summary>One phone driver family and whether this PC has it.</summary>
/// <param name="InfoOnly">Optional (libusb, UsbDk): missing is shown as a note, not a problem.</param>
public sealed record FamilyStatus(string Key, string Title, string Description, bool Ok, bool InfoOnly, string Detail);

/// <summary>The ten phone driver families the shop needs, checked the same way as v10.</summary>
public static class DriverHealth
{
    private const string Missing = "غير مثبّت";

    public static IReadOnlyList<FamilyStatus> Evaluate(DriverStoreSnapshot pc)
    {
        ArgumentNullException.ThrowIfNull(pc);
        var rows = new List<FamilyStatus>(10);

        List<DriverPackage> By(string pattern)
        {
            var rx = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return pc.Packages.Where(p => rx.IsMatch(p.Provider + " " + p.Original)).ToList();
        }
        string? Service(params string[] names)
        {
            foreach (var n in names)
                foreach (var kv in pc.Services)
                    if (string.Equals(kv.Key, n, StringComparison.OrdinalIgnoreCase)) return kv.Key;
            return null;
        }
        string FirstTwo(List<DriverPackage> p) => string.Join(", ", p.Take(2).Select(x => x.Original));

        // Samsung: either its USB services or a Samsung package
        {
            var svc = Service("dg_ssudbus", "ssudmdm");
            var p = By("samsung");
            string detail = svc is not null ? "خدمة " + svc : p.Count > 0 ? (p[0].Original + " " + p[0].Version).Trim() : Missing;
            rows.Add(new("samsung", "Samsung", "MTP · ADB · Modem · Download (Odin)", svc is not null || p.Count > 0, false, detail));
        }
        {
            var p = By("mediatek|mtk");
            rows.Add(new("mtk", "MediaTek", "VCOM · Preloader · BROM", p.Count > 0, false, p.Count > 0 ? FirstTwo(p) : Missing));
        }
        {
            var p = By("qualcomm|qcser|qdloader");
            rows.Add(new("qc", "Qualcomm", "EDL 9008 · Diag", p.Count > 0, false, p.Count > 0 ? FirstTwo(p) : Missing));
        }
        {
            var p = By("spreadtrum|unisoc|sprd|sciu2s");
            rows.Add(new("spd", "Unisoc / SPD", "SPD Download", p.Count > 0, false, p.Count > 0 ? FirstTwo(p) : Missing));
        }
        {
            var p = By("google|clockworkmod|android_winusb|androidwinusb|adb");
            rows.Add(new("adb", "ADB / Fastboot العام", "Google · Universal ADB", p.Count > 0, false,
                p.Count > 0 ? FirstTwo(p) : Missing + " — بعض الجوالات ما بيظهر ADB"));
        }
        {
            var p = By("huawei");
            rows.Add(new("huawei", "Huawei", "HDB", p.Count > 0, false, p.Count > 0 ? p[0].Original : Missing));
        }
        {
            var svc = Service("Apple Mobile Device Service");
            var p = By("apple");
            string detail = svc is not null ? "خدمة Apple: " + pc.Services[svc] : p.Count > 0 ? p[0].Original : Missing;
            rows.Add(new("apple", "Apple", "iPhone · 3uTools · iTunes", svc is not null || p.Count > 0, false, detail));
        }
        {
            bool filters = pc.WpdClassFilters.Any(f => !string.IsNullOrWhiteSpace(f));
            string detail = !pc.MtpInfPresent ? "wpdmtp.inf مفقود" : filters ? "في فلتر غريب على فئة MTP" : "سليم";
            rows.Add(new("mtp", "MTP (نقل الملفات)", "تعريف ويندوز الأصلي", pc.MtpInfPresent && !filters, false, detail));
        }
        {
            var p = By("libusb");
            rows.Add(new("libusb", "libusb", "تحتاجه TR Tools", p.Count > 0, true,
                p.Count > 0 ? (p[0].Original + " " + p[0].Version).Trim() : "غير موجود (عادي إذا ما بتستعمل TR Tools)"));
        }
        {
            var svc = Service("UsbDk");
            rows.Add(new("usbdk", "UsbDk", "تحتاجه Chimera", svc is not null, true,
                svc is not null ? "موجود (" + pc.Services[svc] + ")" : "غير موجود (Chimera بتثبّته لحالها)"));
        }
        return rows;
    }
}
