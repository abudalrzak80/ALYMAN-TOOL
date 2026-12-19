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
    bool InsiderLeft = false);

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

    /// <summary>The newest Windows 11 build released to everyone (25H2). A higher build is almost always a preview.</summary>
    public const int LatestRelease = 26200;

    public static string Name(WindowsFacts f)
    {
        ArgumentNullException.ThrowIfNull(f);
        return (f.Build >= Windows11 ? "ويندوز 11" : "ويندوز 10") + " (build " + f.Build.ToString(CultureInfo.InvariantCulture)
            + (f.Ubr > 0 ? "." + f.Ubr.ToString(CultureInfo.InvariantCulture) : string.Empty) + ")";
    }

    /// <param name="appSigned">Whether Windows trusts ALYMAN.exe's own Authenticode signature; null when not known.</param>
    public static IReadOnlyList<ReadinessRow> Evaluate(WindowsFacts f, bool? appSigned = null)
    {
        ArgumentNullException.ThrowIfNull(f);
        var rows = new List<ReadinessRow>();

        if (!string.IsNullOrWhiteSpace(f.InsiderBranch))
            rows.Add(new("insider", "نسخة ويندوز", Readiness.Warn, Name(f) + ": نسخة تجريبية Insider، قناة " + f.InsiderBranch.Trim(),
                "النسخ التجريبية بتتغيّر كل كم أسبوع وبتكسر تعاريف التفليش. ارجع لنسخة عادية: الإعدادات ← Windows Update ← Windows Insider Program"));
        else if (f.InsiderLeft && f.Build > LatestRelease)
            rows.Add(new("insider", "نسخة ويندوز", Readiness.Warn, Name(f) + ": طلعت من Insider، بس النسخة المركّبة لسّا تجريبية",
                "إيقاف النسخ التجريبية ما بيرجّع النسخة لحاله. للرجوع لويندوز 11 العادي: نسخة احتياطية ثم تنصيب نظيف من موقع مايكروسوفت"));
        else if (f.Build > LatestRelease)
            rows.Add(new("insider", "نسخة ويندوز", Readiness.Info, Name(f) + ": رقمها أعلى من آخر نسخة عادية (" + LatestRelease.ToString(CultureInfo.InvariantCulture) + ")، غالباً تجريبية",
                "تأكد من: الإعدادات ← Windows Update ← Windows Insider Program"));
        else if (f.Build < Windows11)
            rows.Add(new("insider", "نسخة ويندوز", Readiness.Warn, Name(f) + ": انتهى دعمها في أكتوبر 2025",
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
                "إطفاؤه من أمان ويندوز ← التحكم بالتطبيقات والمتصفح. انتبه: بعد إطفائه ما بيرجع يشتغل إلا بتنصيب ويندوز من جديد"),
            2 => new("sac", "التحكم الذكي بالتطبيقات (Smart App Control)", Readiness.Info, "بوضع التقييم: ممكن يتفعّل لحاله", "إذا انمنعت أداة تفليش، أطفئه من أمان ويندوز"),
            0 => new("sac", "التحكم الذكي بالتطبيقات (Smart App Control)", Readiness.Ok, "مطفأ", string.Empty),
            _ => new("sac", "التحكم الذكي بالتطبيقات (Smart App Control)", Readiness.Info, "غير موجود على هذه النسخة", string.Empty),
        });

        // ALYMAN itself is not Authenticode-signed: with Smart App Control on, Windows may block it like any unsigned tool
        if (appSigned is false)
            rows.Add(f.SmartAppControl is 1 or 2
                ? new("appsign", "توقيع ALYMAN", Readiness.Warn, "ALYMAN.exe مو موقّع رقمياً، و Smart App Control " + (f.SmartAppControl == 1 ? "مفعّل" : "بوضع التقييم") + ": ممكن يمنعه هو كمان",
                    "إذا انمنع ALYMAN أو أداة تفليش: أمان ويندوز ← التحكم بالتطبيقات والمتصفح ← Smart App Control ← مطفأ. قرارك إنت، وبعد الإطفاء ممكن ما يرجع إلا بتنصيب ويندوز من جديد")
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
