using Alyman.Core.Pc;

namespace Alyman.Core.Devices;

/// <summary>Green: ready. Yellow: works, but something is worth fixing first. Red: it will not work until fixed.</summary>
public enum StepLevel { Ready, Attention, Problem }

/// <summary>One USB part (interface) of a phone as Windows reports it now.</summary>
/// <param name="Minor">The part's mark stops nothing (e.g. the phone's tethering interface, see DeviceProblem.Triage).</param>
public sealed record PhonePart(string InstanceId, string Name, int Code, bool Minor = false);

/// <summary>Everything known about one plugged phone, gathered from the live scan.</summary>
/// <param name="Title">What to call it: the model when known, else brand and mode.</param>
/// <param name="LinkLevel">The cable/port verdict level ("ok", "info", "warn", "bad", "plain"), empty when none.</param>
/// <param name="GuardKey">The guard's key when Windows replaced this phone's kept driver; empty otherwise.</param>
public sealed record PhoneSituation(string Key, string Title, PhoneMode Mode, IReadOnlyList<PhonePart> Parts,
    string LinkLevel = "", string LinkChip = "", string LinkAdvice = "", string GuardKey = "", bool HasAdb = false);

/// <summary>
/// What the phone's card says and the one button it offers.
/// Action: "heal" (Arg = instance ID: the full repair, the technician clicked), "guard" (Arg = guard key),
/// "page" (Arg = a page of the program), or "" (nothing to press: the sentence says what to do by hand).
/// </summary>
public sealed record NextStep(StepLevel Level, string Rule, string Sentence, string Action, string Arg, string Label)
{
    /// <summary>A folded "what to try" under the sentence: its title, and the steps done by hand on the phone. Empty when none.</summary>
    public string HelpTitle { get; init; } = string.Empty;
    public IReadOnlyList<string> Help { get; init; } = [];
}

/// <summary>
/// «الخطوة الجاية»: one fixed, ordered table of rules (the first that matches wins), each with its tests. No guess
/// and no hidden logic: what the card says can always be traced to one row here.
/// </summary>
public static class NextSteps
{
    /// <summary>
    /// Samsung's Auto Blocker («Blocks commands by USB cable», «Blocks software updates by USB cable») can keep a healthy
    /// phone from answering the PC. The PC cannot see that setting, so it is offered as something to check, never
    /// stated as the cause. Every step needs the phone unlocked by its owner.
    /// </summary>
    public static IReadOnlyList<string> SamsungUsbHelp { get; } =
    [
        "افتح قفل الجوال (صاحبه بيفتحه)، واختار «نقل الملفات» من إشعار USB",
        "الإعدادات ← الأمان والخصوصية ← Auto Blocker (الحظر التلقائي) ← إطفاء. وإذا «أقصى القيود» (Maximum restrictions) شغّالة، اطفيها كمان",
        "الإعدادات ← خيارات المطوّر ← فعّل «تصحيح USB»، وبعدها افصل الكابل ووصله واقبل رسالة الكمبيوتر على الشاشة",
        "بعد ما تخلص، رجّع Auto Blocker متل ما كان: هو حماية للزبون. وببعض النسخ ممكن يرجع يشتغل لحاله",
    ];

    /// <summary>In Download mode: only for a tool that is refused.</summary>
    public static IReadOnlyList<string> SamsungFlashHelp { get; } =
    [
        "Auto Blocker بيمنع تركيب نظام غير معتمد من سامسونج عن طريق الكابل",
        "إذا الجوال بيقلع: افتحه، وروح على الإعدادات ← الأمان والخصوصية ← Auto Blocker ← إطفاء، وارجع لوضع Download",
        "تأكد كمان إنو الروم رسمي، ولنفس الموديل، ومو أقدم من حماية الجوال (البت)",
    ];

    /// <summary>Codes that mean the driver is missing or does not load (Device Manager's yellow mark).</summary>
    private static bool DriverTrouble(int code) => code is 1 or 10 or 18 or 28 or 31 or 32 or 37 or 39 or 48 or 52;

    /// <summary>
    /// The part of the phone whose mark counts most, null when all of them work: first the hardware itself failing (no driver
    /// can fix that), then a driver that is missing or does not load, then any other mark. Code 45 is a part that is not plugged in.
    /// </summary>
    public static PhonePart? Fault(IEnumerable<PhonePart> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        return parts.Where(p => !p.Minor && p.Code is not (0 or 45)).OrderBy(p => p.Code == 43 ? 0 : DriverTrouble(p.Code) ? 1 : 2).FirstOrDefault();
    }

    private static NextStep Mend(PhonePart p)
    {
        string code = " (رمز " + p.Code.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
        return p.Code switch
        {
            43 => new(StepLevel.Problem, "hardware", "ويندوز بيقول الجهاز ما بيستجيب (رمز 43): بدّل الكابل أو المنفذ، وإذا ضل، أعد تشغيل الجوال", "", p.InstanceId, ""),
            1 or 28 => new(StepLevel.Problem, "driver", "ناقصه تعريف", "heal", p.InstanceId, "ركّب التعريف"),
            // refused by Windows: a newer signed driver first; the PC page says which and why, and the last resort
            48 => new(StepLevel.Problem, "blocked", "ويندوز منع تعريفه (رمز 48، غالباً «سلامة الذاكرة»). التفاصيل: الكمبيوتر ← الأعطال", "heal", p.InstanceId, "دوّر على بديل موقّع"),
            52 => new(StepLevel.Problem, "blocked", "توقيع تعريفه مش موثوق (رمز 52). التفاصيل: الكمبيوتر ← الأعطال", "heal", p.InstanceId, "دوّر على بديل موقّع"),
            _ when DriverTrouble(p.Code) => new(StepLevel.Problem, "driver", "تعريفه موجود بس ما عم يشتغل" + code, "heal", p.InstanceId, "ركّب التعريف"),
            19 => new(StepLevel.Problem, "mark", "إعدادات تعريفه خربانة بويندوز" + code, "heal", p.InstanceId, "صلّحه"),
            _ => AutoHeal.ActionFor(p.Code) switch
            {
                HealAction.Enable => new(StepLevel.Problem, "mark", "مطفي من مدير الأجهزة" + code, "heal", p.InstanceId, "شغّله"),
                HealAction.Reboot => new(StepLevel.Problem, "mark", "ويندوز بدّه إعادة تشغيل الكمبيوتر ليشتغل الجوال" + code, "", p.InstanceId, ""),
                HealAction.Replug or HealAction.Bios => new(StepLevel.Problem, "mark", "ويندوز ما قدر يشغّله" + code + ": افصل الكابل ورجّع وصله، أو بدّل المنفذ", "", p.InstanceId, ""),
                _ => new(StepLevel.Problem, "mark", "عليه علامة عطل بويندوز" + code, "heal", p.InstanceId, "صلّحه"),
            },
        };
    }

    public static NextStep Decide(PhoneSituation s)
    {
        ArgumentNullException.ThrowIfNull(s);
        // 1) and 2) a mark in Device Manager
        if (Fault(s.Parts) is { } fault) return Mend(fault);

        // 3) Windows swapped the driver the guard kept for it
        if (s.GuardKey.Length > 0)
            return new(StepLevel.Attention, "guard", "ويندوز بدّل تعريفه المحفوظ، وممكن أداة التفليش ما تشوفه", "guard", s.GuardKey, "رجّع التعريف");

        // 4) the cable or the port is weak: flashing over it can stop half-way
        if (s.LinkLevel is "warn" or "bad")
            return new(StepLevel.Attention, "cable", (s.LinkChip.Length > 0 ? s.LinkChip + ": " : string.Empty) + (s.LinkAdvice.Length > 0 ? s.LinkAdvice : "بدّل الكابل أو جرّب منفذ خلفي"), "", string.Empty, "");

        // 5) a flash mode with a working driver: the flashing tool takes it from here
        if (s.Mode.Service)
            return new(StepLevel.Ready, "flash", "جاهز بوضع " + s.Mode.Label + ": افتح أداة التفليش" + (s.Mode.HintAr.Length > 0 ? " (" + s.Mode.HintAr + ")" : string.Empty), "", string.Empty, "")
            {
                HelpTitle = s.Mode.Family == DriverFamily.Samsung ? "إذا الأداة رفضت التفليش" : string.Empty,
                Help = s.Mode.Family == DriverFamily.Samsung ? SamsungFlashHelp : [],
            };

        // 6) normal mode with ADB: everything can be read
        if (s.HasAdb)
            return new(StepLevel.Ready, "adb", "جاهز: ADB شغّال وبتقدر تقرأ كل معلوماته", "page", "phone", "بطاقة الجوال");

        // 7) a Samsung without ADB: debugging is off, the phone is locked, or Auto Blocker stops USB commands
        if (s.Mode.Family == DriverFamily.Samsung)
            return new(StepLevel.Ready, "samsung-usb", "موصول والتعريف شغّال، بس ADB مو ظاهر. إذا بدك ADB أو الأداة ما عم تشوفه، جرّب الخطوات تحت", "", string.Empty, "")
            { HelpTitle = "سامسونج: افحص Auto Blocker وتصحيح USB", Help = SamsungUsbHelp };

        // 8) any other phone in normal mode without ADB (MTP, charging with data, locked)
        return new(StepLevel.Ready, "connected", "موصول والتعريف شغّال. لقراءة كل شي: فعّل «تصحيح USB» بالجوال، أو اكبس «كل المعلومات» تحت", "", string.Empty, "");
    }
}
