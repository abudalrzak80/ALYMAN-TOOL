using System.Globalization;
using System.Text.RegularExpressions;

namespace Alyman.Core.Pc;

/// <summary>How a driver update is offered: picked by default, left for the technician, or only on purpose.</summary>
public enum UpdateAdvice { Recommended, Optional, Risky }

/// <summary>Where a driver is offered: Microsoft's two places, and the PC maker's own site for what neither has.</summary>
public enum DriverSource { WindowsUpdate, Catalog, Maker }

/// <summary>
/// One driver offered for this PC, next to what the device has now.
/// <paramref name="Id"/> is the page's handle ("u1"…); <paramref name="UpdateId"/> is Microsoft's own.
/// </summary>
/// <param name="Code">The device's problem code now; 0 = working.</param>
/// <param name="Generic">The device runs on Windows' general driver, not its maker's.</param>
/// <param name="Parts">The instance IDs of the devices it is for.</param>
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
    string CurrentInf,
    DriverSource Source = DriverSource.WindowsUpdate,
    int Code = 0,
    bool Generic = false,
    IReadOnlyList<string>? Parts = null)
{
    /// <summary>It was tried and did not go in, or the part did not work with it.</summary>
    public bool Failed { get; init; }

    /// <summary>Its maker does not say which devices it is for: chosen by its kind and the chip's maker, and looked into before anything is installed.</summary>
    public bool Guess { get; init; }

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

    /// <summary>The setup class for the library's coarse kind, for a device that has no driver and so no class yet.</summary>
    public static string ClassOf(string? catalogKind) => catalogKind?.Trim().ToUpperInvariant() switch
    {
        "NETWORKING" => "Net", "VIDEO" => "Display", "SOUND" => "MEDIA", "BLUETOOTH" => "Bluetooth", "CAMERA" => "Camera", _ => string.Empty,
    };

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
        return Newer(u.NewVersion, u.NewDate, u.CurrentVersion, u.CurrentDate);
    }

    /// <summary>The date Windows gives all its own general drivers, so that any maker's driver counts as newer.</summary>
    private static readonly DateTime Inbox = new(2006, 6, 21);

    public static bool Newer(string version, DateTime? date, string currentVersion, DateTime? currentDate)
    {
        ArgumentNullException.ThrowIfNull(currentVersion);
        if (currentDate is null && currentVersion.Length == 0) return true;
        if (date is { } nd && currentDate is { } cd)
        {
            if (cd.Date == Inbox && nd.Date > Inbox) return true;
            // the library and Windows write one driver's date a day apart (time zones): that is the same driver
            if (Math.Abs((nd.Date - cd.Date).TotalDays) > 1) return nd.Date > cd.Date;
        }
        if (Version.TryParse(version, out var nv) && Version.TryParse(currentVersion, out var cv)) return nv > cv;
        return date is { } d && (currentDate is null || d.Date > currentDate.Value.Date);
    }

    [GeneratedRegex(@"VID_(067B|0403)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SerialChip();

    private static bool Is(string cls, params string[] names) => names.Contains(cls.Trim(), StringComparer.OrdinalIgnoreCase);

    public static (UpdateAdvice Advice, string Why) Assess(PcDriverUpdate u)
    {
        ArgumentNullException.ThrowIfNull(u);
        if (u.Class.Equals("Firmware", StringComparison.OrdinalIgnoreCase))
            return (UpdateAdvice.Risky, "تحديث فيرموير: بيكتب على العتاد نفسه، وانقطاع الكهربا أثناءه ممكن يعطّل الجهاز. لا تثبّته إلا لسبب واضح");
        if (u.Failed)
            return (UpdateAdvice.Risky, "انجرّب قبل شوي وما ركب أو ما ناسب القطعة، والسبب بالسجل. فيك تجرّبه مرة تانية بعد إعادة تشغيل الكمبيوتر");
        if (u.Device.Length == 0)
            return (UpdateAdvice.Optional, "ما لقيت الجهاز موصول هلّق");
        if (u.CurrentDate is null && u.CurrentVersion.Length == 0)
            return (UpdateAdvice.Recommended, u.Guess ? "الجهاز ما عليه تعريف. " + u.Manufacturer + " ما كاتبة لأي قطعة هالحزمة بالضبط: بتنزل وبتنفحص، وإذا ما طلعت إله ما بيتركب شي" : "الجهاز ما عليه تعريف");
        if (u.Code != 0 && u.Source != DriverSource.WindowsUpdate)
            return (UpdateAdvice.Recommended, "التعريف المثبّت مو شغّال (رمز " + u.Code.ToString(CultureInfo.InvariantCulture) + ")، وهاد تعريف تاني إله");
        if (!IsNewer(u))
            return (UpdateAdvice.Optional, "المثبّت أحدث أو بنفس العمر");
        // a newer driver from these two makers refuses copied chips (code 10), and most repair cables and boxes have one
        if (SerialChip().Match(u.HardwareId) is { Success: true } chip)
            return (UpdateAdvice.Risky, "محوّل USB-COM من " + (chip.Groups[1].Value == "0403" ? "FTDI" : "Prolific") + ": التعريف الجديد بيوقّف القطع التقليد. إذا الكابل أو البوكس شغّال معك، اتركه");
        if (Is(u.Class, "SCSIAdapter", "HDC"))
            return (UpdateAdvice.Risky, "متحكّم الأقراص شغّال: تعريف غلط هون ممكن يمنع ويندوز يقلع. حدّثه بس إذا في مشكلة بالأقراص");
        if (Is(u.Class, "Display"))
            return u.Generic
                ? (UpdateAdvice.Recommended, "كرت الشاشة شغّال بتعريف ويندوز العام: بلا تسريع. هاد تعريف الشركة")
                : (UpdateAdvice.Optional, "كرت الشاشة: في أحدث من المثبّت. إذا الشاشة شغّالة تمام، التحديث على راحتك");
        if (u.Generic)
            return (UpdateAdvice.Optional, "شغّال بتعريف ويندوز العام، وهاد تعريف الشركة (ميزات أكتر)");
        return (UpdateAdvice.Recommended, "أحدث من المثبّت");
    }

    /// <summary>
    /// One list from both of Microsoft's sources: of two offers for the same device only the newer one stays, and Windows
    /// Update's when they are the same driver. What is worth doing comes first.
    /// </summary>
    public static IReadOnlyList<PcDriverUpdate> Merge(IEnumerable<PcDriverUpdate> windowsUpdate, IEnumerable<PcDriverUpdate> catalog)
    {
        ArgumentNullException.ThrowIfNull(windowsUpdate);
        ArgumentNullException.ThrowIfNull(catalog);
        var list = windowsUpdate.ToList();
        foreach (var c in catalog)
        {
            // an add-on or firmware for the same device is another thing than its driver
            bool Rival(PcDriverUpdate w) => w.Parts is { } a && c.Parts is { } b && a.Intersect(b, StringComparer.OrdinalIgnoreCase).Any()
                && !Is(w.Class, "Extension", "SoftwareComponent", "Firmware");
            var rivals = list.Where(Rival).ToList();
            if (rivals.Any(w => !Newer(c.NewVersion, c.NewDate, w.NewVersion, w.NewDate))) continue;
            foreach (var w in rivals) list.Remove(w);
            list.Add(c);
        }
        return Sorted(list);
    }

    /// <summary>What is worth doing first; the page's handles are given anew.</summary>
    public static IReadOnlyList<PcDriverUpdate> Sorted(IEnumerable<PcDriverUpdate> list)
    {
        return list.OrderBy(u => u.Advice).ThenBy(u => u.ClassName, StringComparer.Ordinal).ThenBy(u => u.Device, StringComparer.Ordinal)
            .Select((u, i) => u with { Id = "u" + (i + 1).ToString(CultureInfo.InvariantCulture) }).ToList();
    }

    /// <summary>
    /// The list after an install: what went in is off it, what did not stays, marked and not ticked any more. What was
    /// never reached (the internet was cut, the work was stopped) stays as it was.
    /// </summary>
    /// <param name="how">For each update that was tried, by its UpdateId: whether it went in.</param>
    public static IReadOnlyList<PcDriverUpdate> AfterInstall(IReadOnlyList<PcDriverUpdate> list, IReadOnlyDictionary<string, bool> how)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(how);
        return Sorted(list.Where(u => !(how.TryGetValue(u.UpdateId, out bool well) && well)).Select(u => how.ContainsKey(u.UpdateId) ? u with { Failed = true } : u));
    }

    /// <summary>The parts without a working driver that nothing on the list is for.</summary>
    public static IReadOnlyList<PcPart> LeftOut(IEnumerable<PcPart> parts, IEnumerable<PcDriverUpdate> found)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var served = Served(found);
        return parts.Where(p => PcParts.Need(p) == PartNeed.Missing && !served.Contains(p.InstanceId)).ToList();
    }

    /// <summary>The devices the list has a driver for; an add-on or firmware is none.</summary>
    internal static HashSet<string> Served(IEnumerable<PcDriverUpdate> found)
    {
        ArgumentNullException.ThrowIfNull(found);
        return found.Where(u => !Is(u.Class, "Extension", "SoftwareComponent", "Firmware")).SelectMany(u => u.Parts ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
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
