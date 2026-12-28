using System.Globalization;

namespace Alyman.Core.Pc;

/// <summary>What the Windows settings that decide whether flashing drivers load are set to. Null = could not be read.</summary>
/// <param name="Build">CurrentBuildNumber, e.g. 26100.</param>
/// <param name="Ubr">The update revision after the dot, e.g. 4349.</param>
/// <param name="InsiderBranch">The Insider channel this PC takes builds from; null when not enrolled.</param>
/// <param name="MemoryIntegrity">Core isolation → Memory integrity (HVCI).</param>
/// <param name="SmartAppControl">0 off, 1 on, 2 evaluation.</param>
/// <param name="VulnerableDriverBlocklist">Microsoft's vulnerable driver blocklist.</param>
/// <param name="SecureBoot">UEFI Secure Boot.</param>
/// <param name="TestSigning">Booted with TESTSIGNING (unsigned drivers allowed).</param>
/// <param name="Edition">EditionID, e.g. "Professional", "IoTEnterpriseS" (IoT Enterprise LTSC), "EnterpriseS" (Enterprise LTSC).</param>
/// <param name="InsiderLeft">Was enrolled and "Stop getting preview builds" is on: the installed build stays a preview one.</param>
public sealed record WindowsFacts(
    int Build,
    int Ubr,
    string? InsiderBranch,
    bool? MemoryIntegrity,
    int? SmartAppControl,
    bool? VulnerableDriverBlocklist,
    bool? SecureBoot,
    bool? TestSigning,
    bool InsiderLeft = false,
    string Edition = "");

public enum Readiness { Ok, Info, Warn }

public sealed record ReadinessRow(string Key, string Title, Readiness Level, string Detail, string Fix);

/// <summary>
/// Reads the settings that most often stop old flashing drivers (MTK, SPD, libusb…) from loading, and says
/// what each means for the bench. Nothing here is "bad" security-wise: a setting is only worth changing when a
/// driver is actually blocked, so the advice says when, how, and what it costs.
/// </summary>
public static class FlashReadiness
{
    /// <summary>The first Windows 11 build.</summary>
    public const int Windows11 = 22000;

    /// <summary>The Windows 11 versions released to everyone, by their builds (Microsoft's release information).</summary>
    private static readonly Dictionary<int, string> Released = new()
    {
        [22000] = "21H2", [22621] = "22H2", [22631] = "23H2", [26100] = "24H2", [26200] = "25H2", [26300] = "26H2", [28000] = "26H1",
    };

    /// <summary>The newest build of the table above: another one below it is a preview, one above it a preview or newer than this ALYMAN.</summary>
    private const int NewestKnown = 28000;

    private static bool IsReleased(int build) => build < Windows11 || Released.ContainsKey(build);

    /// <summary>
    /// The last day of security updates of a long-term (LTSC) Windows 10, from Microsoft's lifecycle pages; null for
    /// every other edition. The build number alone does not tell: Pro 21H2 and LTSC 2021 are both 19044.
    /// </summary>
    public static DateTime? LongTermEnd(int build, string? edition)
    {
        bool iot = string.Equals(edition, "IoTEnterpriseS", StringComparison.OrdinalIgnoreCase);
        bool ltsc = iot || string.Equals(edition, "EnterpriseS", StringComparison.OrdinalIgnoreCase);
        return (build, ltsc) switch
        {
            (19044, true) => iot ? new DateTime(2032, 1, 13) : new DateTime(2027, 1, 12),
            (17763, true) => new DateTime(2029, 1, 9),
            _ => null,
        };
    }

    public static string Name(WindowsFacts f)
    {
        ArgumentNullException.ThrowIfNull(f);
        return (f.Build >= Windows11 ? "ويندوز 11" : "ويندوز 10") + (Released.TryGetValue(f.Build, out var version) ? " " + version : string.Empty) + " (build " + f.Build.ToString(CultureInfo.InvariantCulture)
            + (f.Ubr > 0 ? "." + f.Ubr.ToString(CultureInfo.InvariantCulture) : string.Empty) + ")";
    }

    /// <param name="appSigned">Whether Windows trusts ALYMAN.exe's own Authenticode signature; null when not known.</param>
    public static IReadOnlyList<ReadinessRow> Evaluate(WindowsFacts f, bool? appSigned = null, DateTime? today = null)
    {
        ArgumentNullException.ThrowIfNull(f);
        var rows = new List<ReadinessRow>();

        if (!string.IsNullOrWhiteSpace(f.InsiderBranch))
            rows.Add(new("insider", "نسخة ويندوز", Readiness.Warn, Name(f) + ": نسخة تجريبية Insider، قناة " + f.InsiderBranch.Trim(),
                "النسخ التجريبية بتتغيّر كل كم أسبوع وبتكسر تعاريف التفليش. ارجع لنسخة عادية: الإعدادات ← Windows Update ← Windows Insider Program"));
        else if (f.InsiderLeft && !IsReleased(f.Build))
            rows.Add(new("insider", "نسخة ويندوز", Readiness.Warn, Name(f) + ": طلعت من Insider، بس النسخة المركّبة لسّا تجريبية",
                "إيقاف النسخ التجريبية ما بيرجّع النسخة لحاله. للرجوع لويندوز 11 العادي: نسخة احتياطية ثم تنصيب نظيف من موقع مايكروسوفت"));
        else if (!IsReleased(f.Build))
            rows.Add(new("insider", "نسخة ويندوز", Readiness.Info, Name(f) + (f.Build > NewestKnown
                    ? ": أحدث من كل النسخ يلي بتعرفها هالنسخة من ALYMAN، ممكن تكون تجريبية" : ": رقمها مو من أرقام النسخ العادية، غالباً تجريبية"),
                "تأكد من: الإعدادات ← Windows Update ← Windows Insider Program"));
        else if (LongTermEnd(f.Build, f.Edition) is { } end && (today ?? DateTime.Today) <= end)
        {
            string until = end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            bool soon = (end - (today ?? DateTime.Today)).TotalDays < 180;
            rows.Add(new("insider", "نسخة ويندوز", soon ? Readiness.Warn : Readiness.Ok, Name(f) + " LTSC: مدعومة بتحديثات الأمان لحد " + until,
                soon ? "نوع النسخة (" + f.Edition + "). قرّب ينتهي الدعم: جهّز البديل من هلّق، وجرّبه على قرص تاني قبل ما تنتقل" : string.Empty));
        }
        else if (f.Build < Windows11)
            rows.Add(new("insider", "نسخة ويندوز", Readiness.Warn, Name(f) + (f.Edition.Length > 0 ? " · " + f.Edition : string.Empty) + ": انتهى دعمها",
                "ما عاد في تحديثات أمان. الأفضل الترقية لويندوز 11 العادي"));
        else
            rows.Add(new("insider", "نسخة ويندوز", Readiness.Ok, Name(f) + ": نسخة عادية", string.Empty));

        rows.Add(f.MemoryIntegrity switch
        {
            true => new("hvci", "سلامة الذاكرة (Memory integrity)", Readiness.Warn, "مفعّلة: بتمنع تحميل تعاريف التفليش القديمة",
                "فقط إذا تعريف انرفض: أمان ويندوز ← أمان الجهاز ← عزل النواة ← أطفئ سلامة الذاكرة ← أعد التشغيل"),
            false => new("hvci", "سلامة الذاكرة (Memory integrity)", Readiness.Ok, "مطفأة: التعاريف القديمة بتتحمّل", string.Empty),
            null => new("hvci", "سلامة الذاكرة (Memory integrity)", Readiness.Info, "تعذّرت القراءة", string.Empty),
        });

        rows.Add(f.SmartAppControl switch
        {
            1 => new("sac", "التحكم الذكي بالتطبيقات (Smart App Control)", Readiness.Warn, "مفعّل: بيمنع برامج التفليش غير الموقّعة",
                "إطفاؤه من أمان ويندوز ← التحكم بالتطبيقات والمتصفح. وبويندوز 11 المحدّث فيك ترجع تشغّله من نفس المكان إيمت ما بدك"),
            2 => new("sac", "التحكم الذكي بالتطبيقات (Smart App Control)", Readiness.Info, "بوضع التقييم: ممكن يتفعّل لحاله", "إذا انمنعت أداة تفليش، أطفئه من أمان ويندوز"),
            0 => new("sac", "التحكم الذكي بالتطبيقات (Smart App Control)", Readiness.Ok, "مطفأ", string.Empty),
            _ => new("sac", "التحكم الذكي بالتطبيقات (Smart App Control)", Readiness.Info, "غير موجود على هذه النسخة", string.Empty),
        });

        // ALYMAN itself is not Authenticode-signed: with Smart App Control on, Windows may block it like any unsigned tool
        if (appSigned is false)
            rows.Add(f.SmartAppControl is 1 or 2
                ? new("appsign", "توقيع ALYMAN", Readiness.Warn, "ALYMAN.exe مو موقّع رقمياً، و Smart App Control " + (f.SmartAppControl == 1 ? "مفعّل" : "بوضع التقييم") + ": ممكن يمنعه هو كمان",
                    "إذا انمنع ALYMAN أو أداة تفليش: أمان ويندوز ← التحكم بالتطبيقات والمتصفح ← Smart App Control ← مطفأ. قرارك إنت، وبويندوز 11 المحدّث فيك ترجع تشغّله من نفس المكان")
                : new("appsign", "توقيع ALYMAN", Readiness.Info, "ALYMAN.exe مو موقّع رقمياً (التحديثات موقّعة بمفتاح اليمان)",
                    "SmartScreen ممكن يقول «برنامج غير معروف» أول مرة: «مزيد من المعلومات» ← «تشغيل على أي حال»"));

        if (f.VulnerableDriverBlocklist is true)
            rows.Add(new("blocklist", "قائمة حظر التعاريف الضعيفة", Readiness.Info, "مفعّلة: بتمنع تعاريف قديمة معروفة بثغرات",
                "إذا انرفض تعريف قديم بالاسم: أمان الجهاز ← عزل النواة ← قائمة حظر التعاريف الضعيفة"));
        else if (f.VulnerableDriverBlocklist is false)
            rows.Add(new("blocklist", "قائمة حظر التعاريف الضعيفة", Readiness.Ok, "مطفأة", string.Empty));

        if (f.TestSigning is true)
            rows.Add(new("testsign", "وضع الاختبار (Test signing)", Readiness.Info, "مفعّل: ويندوز بيقبل تعاريف غير موقّعة", "رجّعه بعد الشغل: bcdedit /set testsigning off"));

        if (f.SecureBoot is { } sb)
            rows.Add(new("secureboot", "الإقلاع الآمن (Secure Boot)", sb ? Readiness.Ok : Readiness.Info, sb ? "مفعّل" : "مطفأ",
                sb ? "وضع الاختبار للتعاريف غير الموقّعة بيحتاج إطفاءه من البيوس" : string.Empty));
        return rows;
    }
}
