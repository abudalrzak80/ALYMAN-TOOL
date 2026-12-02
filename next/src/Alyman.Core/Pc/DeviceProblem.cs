using Alyman.Core.Devices;

namespace Alyman.Core.Pc;

/// <summary>A device with a yellow mark in Device Manager, explained.</summary>
public sealed record DeviceProblem(string Name, string InstanceId, int Code, string Meaning, string Fix, PhoneMode? Phone)
{
    /// <summary>Device Manager problem code → what it means and what to do, in Arabic.</summary>
    public static (string Meaning, string Fix) Explain(int code) => code switch
    {
        1 => ("الجهاز غير مضبوط", "أعد تثبيت التعريف"),
        3 => ("التعريف تالف أو الذاكرة غير كافية", "أعد تثبيت التعريف"),
        10 => ("الجهاز لا يقلع", "أعد تثبيت التعريف أو بدّل منفذ الـ USB"),
        14 => ("يحتاج إعادة تشغيل", "أعد تشغيل الكمبيوتر"),
        18 => ("التعريف يحتاج إعادة تثبيت", "أعد تثبيت التعريف"),
        19 => ("إعدادات الريجستري تالفة", "احذف الجهاز مع تعريفه من مدير الأجهزة ثم أعد التوصيل"),
        21 => ("ويندوز يزيل الجهاز", "أعد تشغيل الكمبيوتر"),
        22 => ("الجهاز معطّل", "فعّله من مدير الأجهزة"),
        24 => ("الجهاز غير موجود أو لا يعمل كما يجب", "تأكد من التوصيل أو الكابل"),
        28 => ("لا يوجد تعريف", "ثبّت تعريف الشركة من صفحة «صحّة التعاريف»"),
        29 => ("الجهاز معطّل من البيوس", "فعّله من إعدادات البيوس"),
        31 => ("ويندوز لا يستطيع تحميل التعريف", "أعد تثبيت التعريف"),
        32 => ("خدمة التعريف معطّلة", "أعد تثبيت التعريف"),
        37 => ("التعريف فشل بالإقلاع", "أعد تثبيت التعريف"),
        39 => ("التعريف تالف أو مفقود", "أعد تثبيت التعريف"),
        43 => ("ويندوز أوقف الجهاز بسبب عطل", "بدّل الكابل أو المنفذ ثم أعد تثبيت التعريف"),
        45 => ("الجهاز غير موصول الآن", ""),
        48 => ("التعريف محظور لأنه غير متوافق", "ثبّت نسخة أحدث من التعريف"),
        52 => ("توقيع التعريف غير موثوق", "ثبّت تعريفاً موقّعاً، أو عطّل فحص التوقيع مؤقتاً"),
        _ => ("رمز المشكلة " + code.ToString(System.Globalization.CultureInfo.InvariantCulture), ""),
    };

    public static DeviceProblem From(string name, string instanceId, int code)
    {
        var (m, f) = Explain(code);
        return new DeviceProblem(name, instanceId, code, m, f, PhoneModes.Identify(instanceId));
    }

    /// <summary>Code 45 (not plugged in now) is not a real problem; leave it out of the list.</summary>
    public bool IsReal => Code is not (0 or 45);
}
