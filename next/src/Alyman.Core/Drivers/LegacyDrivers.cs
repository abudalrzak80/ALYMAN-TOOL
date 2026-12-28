namespace Alyman.Core.Drivers;

/// <summary>How a driver package is signed, as the Windows 11 kernel trust change sees it.</summary>
public enum DriverTrust
{
    /// <summary>Signed by Microsoft's hardware publisher (WHCP / attestation): stays trusted.</summary>
    Microsoft,
    /// <summary>Its own files are only Windows' own drivers (WinUSB, usbser…): nothing of its own loads in the kernel.</summary>
    WindowsDriver,
    /// <summary>Signed by the maker's own certificate (the old cross-signed program): Windows 11 stops trusting it.</summary>
    CrossSigned,
    /// <summary>No catalog, or one whose signature does not match.</summary>
    NotSigned,
}

/// <summary>One phone driver package in the driver store, judged.</summary>
public sealed record LegacyDriver(string Published, string Provider, string Version, string ClassName, IReadOnlyList<string> Files,
    DriverTrust Trust, string Signer, string FirstHardwareId, string Alternative);

/// <summary>Where this PC stands with the change.</summary>
public sealed record LegacyPolicy(bool Applies, string Words);

/// <summary>
/// The Windows 11 change of 2026: the kernel stops trusting drivers signed through the old cross-signed program
/// (many MediaTek, Spreadtrum, Qualcomm, libusb packages of flashing tools). It starts in an evaluation mode on
/// Windows 11 24H2 and later: as long as such a driver loads, Windows stays in evaluation; when none loaded during
/// the evaluation, the protection turns on and they stop loading. Microsoft keeps an allow list of known drivers.
/// </summary>
public static class LegacyDrivers
{
    /// <summary>Windows 11 24H2: the first build the change reaches.</summary>
    public const int FirstBuild = 26100;

    /// <summary>Kernel files that ship with Windows: a package that only uses these brings no kernel code of its own.</summary>
    private static readonly HashSet<string> WindowsFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "winusb.sys", "usbser.sys", "wudfrd.sys", "usbccgp.sys", "rndismp.sys", "rndismp6.sys", "wpdupfltr.sys", "umbus.sys", "hidusb.sys", "usbstor.sys",
    };

    /// <summary>A file name from an INF line such as "%12%\qcusbser.sys".</summary>
    public static string Leaf(string serviceBinary) =>
        (serviceBinary ?? string.Empty).Replace('/', '\\').Split('\\').LastOrDefault()?.Trim().Trim('"') ?? string.Empty;

    /// <param name="signer">The catalog's signer subject; null when there is no valid catalog.</param>
    public static DriverTrust Judge(string? signer, IEnumerable<string> serviceBinaries)
    {
        ArgumentNullException.ThrowIfNull(serviceBinaries);
        var files = serviceBinaries.Select(Leaf).Where(f => f.Length > 0).ToList();
        if (DriverCatalog.IsMicrosoftSigner(signer)) return DriverTrust.Microsoft;
        if (files.Count == 0 || files.All(WindowsFiles.Contains)) return DriverTrust.WindowsDriver;
        return signer is null ? DriverTrust.NotSigned : DriverTrust.CrossSigned;
    }

    /// <summary>The CN of a certificate subject ("MediaTek Inc."), for showing.</summary>
    public static string CommonName(string? subject)
    {
        if (string.IsNullOrWhiteSpace(subject)) return string.Empty;
        foreach (var part in subject.Split(','))
        {
            string p = part.Trim();
            if (p.StartsWith("CN=", StringComparison.OrdinalIgnoreCase)) return p[3..].Trim('"');
        }
        return subject.Trim();
    }

    /// <param name="build">CurrentBuildNumber.</param>
    public static LegacyPolicy Policy(int build) => build >= FirstBuild
        ? new(true, "هالويندوز من النسخ يلي عم توصلها السياسة الجديدة (من تحديث نيسان 2026): ويندوز بيبلّش «بوضع التقييم» والتعاريف القديمة بتشتغل. الحماية بتتفعّل بس إذا مرّ 30 يوم و250 ساعة شغل و3 إقلاعات ولا تعريف قديم انحمّل فيهن. وكل ما انحمّل واحد، عدّاد الساعات والإقلاعات بيرجع من الصفر")
        : new(false, "على هالويندوز السياسة ما بتنطبق. التعاريف القديمة بتضل تشتغل. بتنطبق بس إذا انتقلت لويندوز 11، وبتبلّش هناك بوضع التقييم من الأول");

    /// <summary>For each old (cross-signed or unsigned) package: a Microsoft-signed package in the store that names the same device, if one is there.</summary>
    public static string AlternativeFor(LegacyDriver old, IEnumerable<(string Published, string Provider, string Version, IReadOnlyList<string> Ids)> modern)
    {
        ArgumentNullException.ThrowIfNull(old);
        ArgumentNullException.ThrowIfNull(modern);
        if (old.FirstHardwareId.Length == 0) return string.Empty;
        var m = modern.FirstOrDefault(p => p.Ids.Contains(old.FirstHardwareId, StringComparer.OrdinalIgnoreCase));
        return m.Published is null ? string.Empty : m.Published + " (" + m.Provider + " " + m.Version + ")";
    }

    /// <summary>What the technician does about the change, in order.</summary>
    public static IReadOnlyList<string> Plan(bool applies, int oldCount) =>
    [
        oldCount == 0
            ? "كل تعاريف الجوال هون حديثة أو بتستعمل تعريف ويندوز نفسه: ما في شي يتأثر"
            : "التعاريف القديمة تحت: لكل وحدة إلها بديل حديث (موقّع من مايكروسوفت) استعمل البديل، ولغير هيك دوّر بمكتبة مايكروسوفت",
        "على ويندوز 11: كل كم يوم وصّل جوال بوضع بيستعمل تعريف قديم (BROM، Preloader، EDL، Download، SPD) حتى ينحمّل تعريفه: هيك عدّاد التقييم بيرجع من الأول والتعاريف القديمة بتضل شغّالة",
        "إذا تعريف قديم انمنع بعد التفعيل (رمز 48 أو 52): صفحة «الأعطال» بتقلّك مين هو وشو البديل. وما في داعي تطفي حمايات ويندوز كحل عام",
        applies ? "مايكروسوفت عندها قائمة سماح لتعاريف قديمة معروفة: مش كل تعريف قديم رح يوقف" : "حقيبة نقل المحل بتاخد كل هالتعاريف معك، والبرنامج بيرجّعها بعد الفرمت",
    ];
}
