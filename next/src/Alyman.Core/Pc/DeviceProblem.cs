using System.Text.RegularExpressions;
using Alyman.Core.Devices;

namespace Alyman.Core.Pc;

/// <summary>A device with a yellow mark in Device Manager, explained.</summary>
/// <param name="Minor">Set when the mark does not stop anything that works (why, in Arabic): no auto-repair, no "driver needed" record.</param>
/// <param name="Blocked">For a driver Windows refused (codes 48, 52): which one, why, and what to do (see BlockedDriver).</param>
public sealed partial record DeviceProblem(string Name, string InstanceId, int Code, string Meaning, string Fix, PhoneMode? Phone, string? Minor = null, BlockedAdvice? Blocked = null)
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
        28 => ("لا يوجد تعريف", "ثبّت تعريف الشركة من صفحة «تعاريف الجوال»"),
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

    public const string GpuAudio =
        "صوت HDMI / DisplayPort تبع كرت الشاشة، مش صوت السماعات. بيشتغل لما تثبّت تعريف كرت الشاشة الكامل من موقع الشركة (AMD Adrenalin أو NVIDIA). إذا ما بتطلّع صوت من الشاشة نفسها، تجاهله";

    public const string ExtraInterface =
        "واجهة إضافية لجهاز شغّال (أزرار إضافية، إضاءة، أو برنامج الشركة). الجهاز نفسه شغّال وما بتأثر على الشغل. بتنحل بتعريف أو برنامج الشركة إذا بدك هالميزة";

    public const string PhoneNetwork =
        "واجهة إنترنت الجوال (مشاركة الإنترنت أو RmNet)، مش لازمة لا للتفليش ولا للتعريف. رمز 48 معناه إنو ويندوز منع تعريفها القديم (غالباً بسبب «تكامل الذاكرة»). باقي واجهات الجوال شغّالة، تجاهلها";

    public const string EmptyPs2Port =
        "فتحة PS/2 (المدوّرة القديمة) فاضية: البيوس بيعلن عنها حتى لو ما في شي موصول عليها، وعندك واحد تاني شغّال. ما في شي بدّه إصلاح. إذا عندك ماوس أو كيبورد موصول على الفتحة المدوّرة وما عم يشتغل، طفّي الكمبيوتر وتأكد من وصلته";

    [GeneratedRegex(@"^ACPI\\PNP(?:(?<kb>03)|0F)[0-9A-F]{2}\\", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Ps2Port();

    /// <summary>
    /// The empty PS/2 port of a desktop: the BIOS announces it at every start, nothing answers on it, and Windows marks it
    /// code 24. Removing the entry never helps, it is back after the next start. Real when no other keyboard (or mouse, for
    /// the mouse port) works, and always on a laptop, whose own keyboard and touchpad are often PS/2.
    /// </summary>
    public static string? EmptyPs2(string instanceId, int code, bool otherKeyboard, bool otherMouse, bool laptop)
    {
        if (code != 24 || laptop || Ps2Port().Match(instanceId ?? string.Empty) is not { Success: true } m) return null;
        return (m.Groups["kb"].Success ? otherKeyboard : otherMouse) ? EmptyPs2Port : null;
    }

    [GeneratedRegex(@"\b(?:Ethernet|RmNet|Network Adapter|NDIS|QMI)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NetworkName();

    [GeneratedRegex(@"^(?:PCI\\VEN_(?:1002|10DE)&|HDAUDIO\\FUNC_01&VEN_(?:1002|10DE)&|HDAUDIO\\FUNC_01&VEN_8086&DEV_28)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GpuVendor();

    /// <summary>The Wi-Fi half of an adapter that is also Bluetooth: it calls itself "802.11ax WLAN Adapter", "Wireless_Device"…</summary>
    [GeneratedRegex(@"802\.11|WLAN|Wi-?Fi|Wireless[_ ](?:Device|LAN|Network)|\bNIC\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WifiName();

    [GeneratedRegex(@"^(?:USB|HID)\\(VID_[0-9A-F]{4}&PID_[0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UsbFunction();

    /// <summary>
    /// The marks that do not stop anything: the HDMI sound of a graphics card (AMD / NVIDIA, Intel display audio), and a
    /// spare interface of a mouse, keyboard or headset whose other part works. A phone, the main mouse or keyboard function,
    /// and a device with nothing else working are never minor.
    /// </summary>
    /// <param name="compatibleIds">The device's compatible IDs (CC_0403 is an HD Audio controller).</param>
    /// <param name="workingIds">Instance IDs of every device that works now.</param>
    public static string? Triage(string instanceId, string name, IReadOnlyList<string> compatibleIds, IEnumerable<string> workingIds)
    {
        ArgumentNullException.ThrowIfNull(compatibleIds);
        ArgumentNullException.ThrowIfNull(workingIds);
        if (string.IsNullOrEmpty(instanceId)) return null;

        if (GpuVendor().IsMatch(instanceId))
        {
            bool hdmiAudio = instanceId.StartsWith("HDAUDIO", StringComparison.OrdinalIgnoreCase)
                || compatibleIds.Any(c => c.Contains("CC_0403", StringComparison.OrdinalIgnoreCase))
                || (name ?? string.Empty).Contains("Audio", StringComparison.OrdinalIgnoreCase);
            return hdmiAudio ? GpuAudio : null;
        }

        // a phone's network part (tethering, Qualcomm RmNet / QMI): never needed to flash or to see the phone
        if (PhoneModes.Identify(instanceId, compatibleIds) is not null)
            return NetworkName().IsMatch(name ?? string.Empty) || compatibleIds.Any(c => c.StartsWith(@"USB\Class_E0", StringComparison.OrdinalIgnoreCase))
                ? PhoneNetwork : null;
        if (UsbFunction().Match(instanceId) is not { Success: true } m) return null;
        bool spare = instanceId.StartsWith("HID", StringComparison.OrdinalIgnoreCase) || instanceId.Contains("&MI_", StringComparison.OrdinalIgnoreCase);
        if (!spare || WifiName().IsMatch(name ?? string.Empty)) return null;
        // Android's own class (ADB / Fastboot) on any brand is never a spare part
        if (compatibleIds.Any(c => c.Contains("SubClass_42", StringComparison.OrdinalIgnoreCase))) return null;
        if (compatibleIds.Any(c => c.Contains("HID_DEVICE_SYSTEM_MOUSE", StringComparison.OrdinalIgnoreCase) || c.Contains("HID_DEVICE_SYSTEM_KEYBOARD", StringComparison.OrdinalIgnoreCase))) return null;
        string key = m.Groups[1].Value;
        bool sibling = workingIds.Any(w => !w.Equals(instanceId, StringComparison.OrdinalIgnoreCase)
            && UsbFunction().Match(w) is { Success: true } wm && wm.Groups[1].Value.Equals(key, StringComparison.OrdinalIgnoreCase)
            && (w.StartsWith("HID", StringComparison.OrdinalIgnoreCase) || w.Contains("&MI_", StringComparison.OrdinalIgnoreCase)));
        return sibling ? ExtraInterface : null;
    }

    /// <summary>Code 45 (not plugged in now) is not a real problem; leave it out of the list.</summary>
    public bool IsReal => Code is not (0 or 45);
}
