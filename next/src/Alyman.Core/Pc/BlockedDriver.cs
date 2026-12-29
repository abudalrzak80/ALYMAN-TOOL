namespace Alyman.Core.Pc;

/// <summary>What is known about a driver Windows refused (codes 48 and 52), and the PC settings that refuse drivers.</summary>
/// <param name="SysFile">The driver's own file (e.g. "qcusbser.sys"); empty when not known.</param>
/// <param name="ByPolicy">Windows wrote that its driver policy of 2026 stopped it (see Drivers\DriverPolicy).</param>
public sealed record BlockedFacts(int Code, string Description, string Provider, string Version, string Inf, string SysFile,
    bool? MemoryIntegrity, bool? Blocklist, bool? SecureBoot, bool ByPolicy = false);

/// <summary>
/// The advice: which driver by name, why, the safe steps first (a newer signed driver), and only then the last resort
/// with what it costs. Turning a protection off is never the first answer, and never a general one.
/// </summary>
public sealed record BlockedAdvice(string Title, string Why, IReadOnlyList<string> Steps, string LastResort, string LastResortCost);

public static class BlockedDriver
{
    private static string Name(BlockedFacts f)
    {
        string d = f.Description.Trim();
        return d.Length > 0 ? d : f.SysFile.Length > 0 ? f.SysFile : "هالجهاز";
    }

    /// <summary>"from Qualcomm · v2.1.2.2 · qcusbser.sys · oem23.inf": what identifies the driver, as far as it is known.</summary>
    public static string Who(BlockedFacts f)
    {
        ArgumentNullException.ThrowIfNull(f);
        var parts = new List<string>();
        if (f.Provider.Trim().Length > 0) parts.Add("من " + f.Provider.Trim());
        if (f.Version.Trim().Length > 0) parts.Add("v" + f.Version.Trim());
        if (f.SysFile.Length > 0) parts.Add(f.SysFile);
        if (f.Inf.Trim().Length > 0) parts.Add(f.Inf.Trim());
        return string.Join(" · ", parts);
    }

    /// <summary>The advice for code 48 or 52, and for any driver the policy stopped; null for any other code.</summary>
    public static BlockedAdvice? Explain(BlockedFacts f)
    {
        ArgumentNullException.ThrowIfNull(f);
        string name = Name(f);
        string who = Who(f);
        string tail = who.Length > 0 ? " (" + who + ")" : string.Empty;
        bool vendor = f.Provider.Trim().Length > 0 && !f.Provider.Trim().StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase);
        var steps = new List<string>
        {
            "اكبس «دوّر على بديل موقّع»: اليمان بيدوّر بالخزنة ومكتبة مايكروسوفت وويندوز أبديت على نسخة أحدث موقّعة بتقبلها هالويندوز",
        };
        if (vendor) steps.Add("أو نزّل أحدث تعريف من موقع " + f.Provider.Trim() + " الرسمي، وحطه بخزنة اليمان");
        steps.Add("إذا هالجهاز مش لازم لشغلك (متل واجهة إنترنت الجوال)، تجاهله: باقي الأجهزة ما بتتأثر");

        if (f.ByPolicy)
            return new BlockedAdvice("سياسة ويندوز الجديدة وقّفت تعريف «" + name + "»" + tail,
                "التعريف موقّع بالطريقة القديمة (من الشركة مش من مايكروسوفت) ومش على لائحة السماح تبع مايكروسوفت. الجوال والكابل ما فيهن شي",
                steps, string.Empty, string.Empty);
        if (f.Code == 48)
        {
            string why = (f.MemoryIntegrity, f.Blocklist) switch
            {
                (true, true) => "غالباً «سلامة الذاكرة» مفعّلة وهالتعريف قديم ما بيتوافق معها، وممكن يكون على قائمة مايكروسوفت للتعاريف الضعيفة",
                (true, _) => "«سلامة الذاكرة» (Memory integrity) مفعّلة، وهالتعريف مبني بطريقة قديمة ما بتتوافق معها",
                (_, true) => "هالتعريف على قائمة مايكروسوفت للتعاريف الضعيفة: فيه ثغرة معروفة بتستعملها برامج ضارة",
                _ => "ويندوز منعه لأنه معروف بمشاكل مع هالنسخة من ويندوز",
            };
            (string last, string cost) = f.MemoryIntegrity == true
                ? ("أمان ويندوز ← أمان الجهاز ← عزل النواة ← أطفئ «سلامة الذاكرة» ← أعد التشغيل. ولما تخلص شغلك، رجّعها",
                   "الإطفاء بيخفّف حماية قلب ويندوز من البرامج الضارة. لا تتركها مطفية، ولا تطفيها إذا في بديل موقّع")
                : f.Blocklist == true
                    ? ("أمان ويندوز ← أمان الجهاز ← عزل النواة ← أطفئ «قائمة حظر التعاريف الضعيفة» ← أعد التشغيل",
                       "هالتعريف فيه ثغرة معروفة. هاد آخر حل، بس لجهاز ما إله أي بديل، ورجّعها بعد الشغل")
                    : (string.Empty, string.Empty);
            return new BlockedAdvice("ويندوز منع تعريف «" + name + "»" + tail, why, steps, last, cost);
        }
        if (f.Code == 52)
        {
            string last = "وضع الاختبار: موجّه الأوامر كمسؤول ← bcdedit /set testsigning on ← أعد التشغيل"
                          + (f.SecureBoot == true ? ". بيحتاج أول شي إطفاء «الإقلاع الآمن» (Secure Boot) من البيوس" : string.Empty);
            return new BlockedAdvice("توقيع تعريف «" + name + "» مش موثوق" + tail,
                "ويندوز بيقبل بس تعاريف موقّعة. هالتعريف مش موقّع، أو توقيعه انتهى، أو ملفه تعدّل بعد التوقيع",
                steps, last, "بيخلّي ويندوز يقبل أي تعريف غير موقّع، حتى الضار. رجّعه أول ما تخلص: bcdedit /set testsigning off");
        }
        return null;
    }
}
