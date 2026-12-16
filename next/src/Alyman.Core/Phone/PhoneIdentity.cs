using System.Text.RegularExpressions;
using Alyman.Core.Devices;

namespace Alyman.Core.Phone;

/// <summary>
/// Who a plugged-in phone is, read without unlocking it and without opening its files.
/// Model is the maker's model code (SM-S938B, RMX3941…) or a code name; empty when the phone does not tell.
/// </summary>
/// <param name="Extra">Firmware and region when the phone gives them (Samsung Download mode).</param>
/// <param name="Source">Where it came from: "usb" (the USB name), "download" (Samsung Download mode), "fastboot".</param>
/// <param name="Note">Why there is no model, and what to do, when Model is empty.</param>
public sealed record PhoneIdentity(string Model, string Extra, string Source, string Note)
{
    public static PhoneIdentity None(string note) => new(string.Empty, string.Empty, string.Empty, note);
}

/// <summary>What each mode of each brand can say about itself, and the notes for when it says nothing.</summary>
public static partial class PhoneIdentify
{
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 ._+()/-]{1,47}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeText();

    /// <summary>A value fit to show: printable, short, no markup.</summary>
    public static string Clean(string? s)
    {
        string t = (s ?? string.Empty).Trim().Replace('_', ' ');
        return SafeText().IsMatch(t) ? t : string.Empty;
    }

    /// <summary>
    /// Parses the answer of Samsung Download mode to "DVIF": "@#MODEL=SM-S938B;VER=…;SALES=EUX;…#@".
    /// Keys come back in upper case; anything outside the @# … #@ frame is ignored when the frame is there.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ParseDvif(string? text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string t = text ?? string.Empty;
        int a = t.IndexOf("@#", StringComparison.Ordinal), b = t.IndexOf("#@", StringComparison.Ordinal);
        if (a >= 0 && b > a) t = t[(a + 2)..b];
        foreach (var part in t.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0) continue;
            string k = part[..eq].Trim().ToUpperInvariant(), v = part[(eq + 1)..].Trim();
            if (k.Length is > 0 and <= 16 && !map.ContainsKey(k)) map[k] = v;
        }
        return map;
    }

    /// <summary>The identity from a DVIF answer; null when it has no model.</summary>
    public static PhoneIdentity? FromDvif(string? text)
    {
        var v = ParseDvif(text);
        string model = Clean(v.GetValueOrDefault("MODEL"));
        if (model.Length == 0) return null;
        string fw = Clean(v.GetValueOrDefault("VER") ?? v.GetValueOrDefault("FWVER"));
        string region = Clean(v.GetValueOrDefault("SALES"));
        string extra = string.Join(" · ", new[] { fw.Length > 0 ? "النظام " + fw : "", region.Length > 0 ? "المنطقة " + region : "" }.Where(x => x.Length > 0));
        return new PhoneIdentity(model, extra, "download", string.Empty);
    }

    /// <summary>The identity from fastboot's "product" (a code name such as "garnet"); null when empty.</summary>
    public static PhoneIdentity? FromFastboot(string? product)
    {
        string p = Clean(product);
        return p.Length == 0 ? null : new PhoneIdentity(p, "الاسم الرمزي من البوتلودر", "fastboot", string.Empty);
    }

    /// <summary>The identity from the name the phone itself gives over USB (already filtered by PhoneNames.Model).</summary>
    public static PhoneIdentity? FromUsbName(string? model)
    {
        string m = Clean(model);
        return m.Length == 0 ? null : new PhoneIdentity(m, string.Empty, "usb", string.Empty);
    }

    /// <summary>
    /// Why the model is not known, by brand and mode, and the one step that shows it. A locked phone hides most of
    /// itself on purpose; these are the ways that work without unlocking it.
    /// </summary>
    public static string NoteFor(PhoneMode? mode)
    {
        if (mode is null) return string.Empty;
        return (mode.Brand, mode.Mode) switch
        {
            ("Samsung", var m) when m.StartsWith("Download", StringComparison.Ordinal) =>
                "ما قدرت اقرأ الموديل من وضع Download: سكّر Odin أو أي برنامج فاتح المنفذ، وافصل الجوال ورجّع وصله",
            ("Samsung", _) =>
                "سامسونج ما بتبعت اسم الموديل وهي مقفولة. لتعرفه بدون فتح القفل: طفّي الجوال، ووصّل الكابل وإنت ضاغط صوت فوق + صوت تحت (وضع Download)، والبرنامج بيقرأه لحاله",
            ("MediaTek", "BROM" or "Preloader" or "DA") =>
                "هالوضع بيعطي رقم الشريحة بس، مش اسم الجوال. شوف الموديل على ملصق الجوال أو بعلبته",
            ("Qualcomm", "EDL 9008" or "Dump 900E") =>
                "وضع EDL بيعطي رقم الشريحة بس، مش اسم الجوال",
            ("Apple", _) =>
                "آيفون ما بيبعت موديله قبل ما تكبس «Trust» على الجوال",
            ("Android", "Fastboot") =>
                "ما قدرت اقرأ الاسم من البوتلودر: تأكّد إنو fastboot موجود بمجلد Tools\\platform-tools",
            _ when mode.Service =>
                "هالوضع ما بيعطي اسم الجوال",
            _ =>
                "الجوال ما بعت اسمه وهو مقفول. افتح القفل، أو أدخله وضع التفليش تبع شركته، أو شوف الموديل على الملصق",
        };
    }

    /// <summary>The phone's own serial from a USB instance ID ("USB\VID_…&amp;PID_…\R58M12ABCDE"); empty for an interface.</summary>
    public static string SerialOf(string? instanceId)
    {
        string id = instanceId ?? string.Empty;
        int i = id.LastIndexOf('\\');
        if (i < 0 || i == id.Length - 1) return string.Empty;
        string tail = id[(i + 1)..];
        // Windows makes up "7&2a1b&0&1" when the device has no serial of its own
        return tail.Contains('&', StringComparison.Ordinal) ? string.Empty : tail;
    }
}
