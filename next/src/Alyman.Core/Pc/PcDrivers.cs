using System.Globalization;
using System.Text.RegularExpressions;

namespace Alyman.Core.Pc;

/// <summary>How a driver update is offered: picked by default, left for the technician, or only on purpose.</summary>
public enum UpdateAdvice { Recommended, Optional, Risky }

/// <summary>
/// One driver Windows Update offers this PC, next to what the device has now.
/// <paramref name="Id"/> is the page's handle ("u1"…); <paramref name="UpdateId"/> is Windows Update's own.
/// </summary>
public sealed record PcDriverUpdate(
    string Id,
    string UpdateId,
    string Title,
    string Class,
    string Manufacturer,
    string HardwareId,
    DateTime? NewDate,
    string NewVersion,
    long Bytes,
    string Device,
    string CurrentVersion,
    DateTime? CurrentDate,
    string CurrentInf)
{
    public UpdateAdvice Advice => PcDrivers.Assess(this).Advice;
    public string Why => PcDrivers.Assess(this).Why;
    public string ClassName => PcDrivers.ClassName(Class);
}

/// <summary>An official support page for this PC's hardware.</summary>
public sealed record VendorLink(string Label, string Url);

/// <summary>Rules for updating a whole PC's drivers: what is worth it, what is risky, and where the vendors' own drivers are.</summary>
public static partial class PcDrivers
{
    [GeneratedRegex(@"(\d+\.\d+\.\d+(?:\.\d+)?)\s*\)?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingVersion();

    private static readonly Dictionary<string, string> Classes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Display"] = "كرت الشاشة",
        ["Net"] = "الشبكة",
        ["Bluetooth"] = "البلوتوث",
        ["MEDIA"] = "الصوت",
        ["AudioEndpoint"] = "الصوت",
        ["AudioProcessingObject"] = "الصوت",
        ["System"] = "النظام والشيبست",
        ["USB"] = "منافذ USB",
        ["HIDClass"] = "الإدخال (كيبورد، ماوس، لمس)",
        ["Keyboard"] = "الكيبورد",
        ["Mouse"] = "الماوس",
        ["Camera"] = "الكاميرا",
        ["Image"] = "الكاميرا والسكانر",
        ["Biometric"] = "البصمة",
        ["Firmware"] = "فيرموير / بيوس",
        ["SCSIAdapter"] = "متحكّم التخزين",
        ["HDC"] = "متحكّم التخزين",
        ["DiskDrive"] = "الأقراص",
        ["Printer"] = "الطابعة",
        ["Ports"] = "منافذ COM",
        ["SoftwareComponent"] = "مكوّن برمجي",
        ["Extension"] = "إضافة تعريف",
        ["SecurityDevices"] = "شريحة الأمان (TPM)",
        ["Sensor"] = "الحسّاسات",
        ["Battery"] = "البطارية",
        ["Monitor"] = "الشاشة",
    };

    public static string ClassName(string? cls) =>
        cls is not null && Classes.TryGetValue(cls.Trim(), out var n) ? n : string.IsNullOrWhiteSpace(cls) ? "أخرى" : cls.Trim();

    /// <summary>The driver version at the end of a Windows Update title ("… - Display - 31.0.21921.1000").</summary>
    public static string VersionFromTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return string.Empty;
        var m = TrailingVersion().Match(title);
        return m.Success ? m.Groups[1].Value : string.Empty;
    }

    /// <summary>A WMI date ("20230115000000.******+***") as a date; null when missing or malformed.</summary>
    public static DateTime? WmiDate(string? s) =>
        s is { Length: >= 8 } && DateTime.TryParseExact(s[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>
    /// Is the offered driver newer than the installed one? Dates first (that is how Windows ranks drivers of the same
    /// match), the version when the dates are equal. Unknown current driver = newer (the device has nothing).
    /// </summary>
    public static bool IsNewer(PcDriverUpdate u)
    {
        ArgumentNullException.ThrowIfNull(u);
        if (u.CurrentDate is null && u.CurrentVersion.Length == 0) return true;
        if (u.NewDate is { } nd && u.CurrentDate is { } cd && nd.Date != cd.Date) return nd.Date > cd.Date;
        if (Version.TryParse(u.NewVersion, out var nv) && Version.TryParse(u.CurrentVersion, out var cv)) return nv > cv;
        return u.NewDate is { } d && u.CurrentDate is null && d > DateTime.MinValue;
    }

    public static (UpdateAdvice Advice, string Why) Assess(PcDriverUpdate u)
    {
        ArgumentNullException.ThrowIfNull(u);
        if (u.Class.Equals("Firmware", StringComparison.OrdinalIgnoreCase))
            return (UpdateAdvice.Risky, "تحديث فيرموير: بيكتب على العتاد نفسه، وانقطاع الكهربا أثناءه ممكن يعطّل الجهاز. لا تثبّته إلا لسبب واضح");
        if (u.Device.Length == 0)
            return (UpdateAdvice.Optional, "ما لقيت الجهاز موصول هلّق");
        if (u.CurrentDate is null && u.CurrentVersion.Length == 0)
            return (UpdateAdvice.Recommended, "الجهاز ما عليه تعريف");
        if (!IsNewer(u))
            return (UpdateAdvice.Optional, "المثبّت أحدث أو بنفس العمر");
        if (u.Class.Equals("Display", StringComparison.OrdinalIgnoreCase))
            return (UpdateAdvice.Optional, "كرت الشاشة: تعريف الشركة من موقعها عادة أكمل من نسخة ويندوز أبديت (الرابط تحت)");
        return (UpdateAdvice.Recommended, "أحدث من المثبّت");
    }

    /// <summary>Official driver pages for the GPU, CPU/chipset and board maker of this PC.</summary>
    public static IReadOnlyList<VendorLink> VendorLinks(HardwareInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var links = new List<VendorLink>();
        void Add(string label, string url) { if (!links.Any(l => l.Url == url)) links.Add(new VendorLink(label, url)); }
        bool Has(string text, string word) => text.Contains(word, StringComparison.OrdinalIgnoreCase);

        foreach (var g in info.Gpus.Select(g => g.Name))
        {
            if (Has(g, "Radeon") || Has(g, "AMD")) Add("تعريف كرت الشاشة AMD", "https://www.amd.com/en/support/download/drivers.html");
            else if (Has(g, "NVIDIA") || Has(g, "GeForce") || Has(g, "RTX") || Has(g, "GTX")) Add("تعريف كرت الشاشة NVIDIA", "https://www.nvidia.com/en-us/drivers/");
            else if (Has(g, "Intel")) Add("تعاريف Intel (كشف تلقائي)", "https://www.intel.com/content/www/us/en/support/detect.html");
        }
        if (Has(info.Cpu, "AMD")) Add("تعريف الشيبست AMD", "https://www.amd.com/en/support/download/drivers.html");
        else if (Has(info.Cpu, "Intel")) Add("تعاريف Intel (كشف تلقائي)", "https://www.intel.com/content/www/us/en/support/detect.html");

        string b = info.BoardVendor;
        (string Word, string Label, string Url)[] boards =
        [
            ("Gigabyte", "دعم Gigabyte (اللوحة الأم)", "https://www.gigabyte.com/Support"),
            ("ASUS", "دعم ASUS", "https://www.asus.com/support/"),
            ("Micro-Star", "دعم MSI", "https://www.msi.com/support"),
            ("MSI", "دعم MSI", "https://www.msi.com/support"),
            ("ASRock", "دعم ASRock", "https://www.asrock.com/support/index.asp"),
            ("HP", "دعم HP", "https://support.hp.com/drivers"),
            ("Hewlett", "دعم HP", "https://support.hp.com/drivers"),
            ("Dell", "دعم Dell", "https://www.dell.com/support/home"),
            ("Lenovo", "دعم Lenovo", "https://pcsupport.lenovo.com/"),
            ("Acer", "دعم Acer", "https://www.acer.com/support"),
        ];
        foreach (var (word, label, url) in boards)
        {
            // "HP" must be a whole word: "HP" is inside many names
            bool hit = word == "HP" ? Regex.IsMatch(b, @"(^|\W)HP(\W|$)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)) : Has(b, word);
            if (hit) { Add(label, url); break; }
        }
        return links;
    }
}
