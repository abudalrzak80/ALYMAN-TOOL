using System.Text.RegularExpressions;

namespace Alyman.Core.Pc;

public enum SfcOutcome { Clean, Repaired, Unfixable, Unknown }

/// <summary>
/// Reads the results of Windows' own repair tools. Exit codes come first because they do not
/// depend on the Windows language; the English text is only a fallback.
/// </summary>
public static partial class RepairResult
{
    /// <summary>DISM: 0 = done; 3010 = done, restart needed.</summary>
    public static bool DismOk(int exitCode) => exitCode is 0 or 3010;

    /// <summary>chkdsk /scan: 0 = no errors; 1 = errors found and fixed; 2 = clean-up done; 3 = could not check or errors left.</summary>
    public static bool ChkdskClean(int exitCode) => exitCode is 0 or 2;

    /// <summary>sfc has no documented exit codes; its summary line is the only signal (English Windows).</summary>
    public static SfcOutcome Sfc(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        string all = string.Join(' ', lines);
        if (all.Contains("did not find any integrity violations", StringComparison.OrdinalIgnoreCase)) return SfcOutcome.Clean;
        if (all.Contains("unable to fix", StringComparison.OrdinalIgnoreCase)) return SfcOutcome.Unfixable;
        if (all.Contains("successfully repaired", StringComparison.OrdinalIgnoreCase)) return SfcOutcome.Repaired;
        return SfcOutcome.Unknown;
    }

    /// <summary>Phone vendors whose stale (unplugged) device entries are worth removing.</summary>
    public static IReadOnlySet<string> GhostPhoneVids { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "2717", "04E8", "12D1", "22D9", "2D95", "0E8D", "05C6", "1782" };

    [GeneratedRegex(@"(USB\\VID_([0-9A-F]{4})&PID_[0-9A-F]{4}[^\s]*)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex UsbInstance();

    /// <summary>
    /// Instance IDs of phone devices in the output of <c>pnputil /enum-devices /disconnected</c>.
    /// The labels are translated on non-English Windows, so the ID itself is matched, not the label.
    /// </summary>
    public static IReadOnlyList<string> GhostPhones(IEnumerable<string> pnputilLines)
    {
        ArgumentNullException.ThrowIfNull(pnputilLines);
        var ids = new List<string>();
        foreach (var line in pnputilLines)
        {
            var m = UsbInstance().Match(line);
            if (m.Success && GhostPhoneVids.Contains(m.Groups[2].Value) && !ids.Contains(m.Groups[1].Value, StringComparer.OrdinalIgnoreCase))
                ids.Add(m.Groups[1].Value);
        }
        return ids;
    }
}

/// <summary>The repair tools the app offers, by key.</summary>
public sealed record RepairTool(string Key, string Title, string Description, bool NeedsRestart, string Warning)
{
    public static IReadOnlyList<RepairTool> All { get; } =
    [
        new("mtpfix", "إصلاح MTP الجذري", "لما الجوال ما بيبين بنقل الملفات أو بترجع العلامة الصفراء: يفحص السبب الحقيقي ويصلحه، مع نسخة احتياطية من الريجستري", false, "سيعدّل فلاتر الريجستري ويزيل حزمة MTP تبع سامسونج إذا كانت هي السبب، مع نسخة احتياطية من الاثنين"),
        new("fixnow", "إصلاح مشاكل الجوالات الشائعة", "إطفاء توفير الطاقة على منافذ USB، تشغيل خدمات الجوالات، ومسح مداخل الجوالات العالقة", false, ""),
        new("sysrepair", "إصلاح ملفات ويندوز", "DISM ثم SFC ثم فحص القرص (قراءة فقط). قد يأخذ حتى ساعة", false, ""),
        new("wureset", "تصفير ويندوز أبديت", "يوقف خدمات التحديث ويعيد بناء مجلّدَي التحديث", true, "سيتم إيقاف خدمات التحديث مؤقتاً"),
        new("netreset", "إصلاح الشبكة", "مسح كاش DNS وتصفير Winsock و TCP/IP والبروكسي", true, "قد ينقطع الإنترنت لحظات"),
        new("timesync", "ضبط الوقت والتاريخ", "مزامنة الساعة من الإنترنت. تراخيص أدوات التفليش تفشل إذا الوقت منحرف", false, ""),
        new("spooler", "تصفير طابور الطباعة", "مسح أوامر الطباعة العالقة وإعادة تشغيل الخدمة", false, ""),
        new("iconcache", "إعادة بناء كاش الأيقونات", "يمسح كاش الأيقونات والصور المصغّرة", false, "ستختفي سطح المكتب وشريط المهام لثوانٍ"),
    ];

    public static RepairTool? For(string? key) => All.FirstOrDefault(t => t.Key == key);
}
