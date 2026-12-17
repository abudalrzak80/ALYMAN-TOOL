using System.Text.RegularExpressions;
using Alyman.Core.Devices;

namespace Alyman.Core.Phone;

/// <summary>
/// Who a plugged-in phone is, read without unlocking it and without opening its files.
/// Model is the maker's model code (SM-S938B, RMX3941…) or a code name; empty when the phone does not tell.
/// </summary>
/// <param name="Extra">Firmware and region when the phone gives them (Samsung Download mode).</param>
/// <param name="Source">Where it came from: "usb" (the USB name), "mtp" (the phone's MTP name), "windows" (what Windows
/// keeps for the device), "modem" (a read-only modem query), "download" (Samsung Download mode), "fastboot".</param>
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

    [GeneratedRegex(@"\b([A-Z]{2,5})\(([^()]*)\)", RegexOptions.CultureInvariant)]
    private static partial Regex DevconField();

    /// <summary>
    /// Parses Samsung's answer to the read-only modem query AT+DEVCONINFO:
    /// "+DEVCONINFO: MN(SM-S928B);BASE(SLP);VER(S928BXXU1AXA1/…);…;PRD(EUX);…". Fields are KEY(value).
    /// </summary>
    public static IReadOnlyDictionary<string, string> ParseDevconinfo(IEnumerable<string>? lines)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in lines ?? [])
        {
            int at = line.IndexOf("DEVCONINFO", StringComparison.OrdinalIgnoreCase);
            if (at < 0) continue;
            foreach (Match m in DevconField().Matches(line[at..]))
                map.TryAdd(m.Groups[1].Value, m.Groups[2].Value.Trim());
        }
        return map;
    }

    /// <summary>The identity from AT+DEVCONINFO; null when it has no model. The IMEI and serial it also carries are not kept.</summary>
    public static PhoneIdentity? FromDevconinfo(IEnumerable<string>? lines)
    {
        var v = ParseDevconinfo(lines);
        string model = Clean(v.GetValueOrDefault("MN"));
        if (model.Length == 0) return null;
        string fw = Clean(v.GetValueOrDefault("VER"));
        string region = Clean(v.GetValueOrDefault("PRD"));
        string extra = string.Join(" · ", new[] { fw.Length > 0 ? "النظام " + fw : "", region.Length > 0 ? "المنطقة " + region : "" }.Where(x => x.Length > 0));
        return new PhoneIdentity(model, extra, "modem", string.Empty);
    }

    /// <summary>
    /// The identity from the standard modem query AT+CGMM (model): the first line that is not the echo, OK or ERROR.
    /// Many phones of other makers answer it on their modem port too.
    /// </summary>
    public static PhoneIdentity? FromCgmm(IEnumerable<string>? lines)
    {
        foreach (var raw in lines ?? [])
        {
            string l = raw.Trim();
            if (l.Length == 0 || l.StartsWith("AT", StringComparison.OrdinalIgnoreCase) || l is "OK" || l.Contains("ERROR", StringComparison.OrdinalIgnoreCase)) continue;
            if (l.StartsWith("+CGMM:", StringComparison.OrdinalIgnoreCase)) l = l[6..].Trim();
            string m = Clean(l.Trim('"'));
            if (m.Length > 0) return new PhoneIdentity(m, string.Empty, "modem", string.Empty);
        }
        return null;
    }

    /// <summary>
    /// The identity Windows itself keeps for the device (filled from MTP when the phone was in file-transfer mode, as
    /// shown in "Devices and Printers"): model number first (SM-S928B), else model name, else the phone's MTP name.
    /// </summary>
    public static PhoneIdentity? FromWindows(string? modelNumber, string? modelName, string? mtpName)
    {
        string number = Clean(modelNumber), name = Clean(modelName), mtp = Clean(mtpName);
        if (number.Length > 0) return new PhoneIdentity(number, name.Length > 0 && name != number ? name : mtp != number ? mtp : string.Empty, "windows", string.Empty);
        if (name.Length > 0) return new PhoneIdentity(name, mtp != name ? mtp : string.Empty, "windows", string.Empty);
        return mtp.Length > 0 ? new PhoneIdentity(mtp, string.Empty, "mtp", string.Empty) : null;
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
                "سامسونج ما بتبعت موديلها لحالها وهي مقفولة. اكبس «اقرأ الموديل»: البرنامج بيسأل منفذ المودم تبع الجوال سؤال قراءة بس",
            ("MediaTek", "BROM" or "Preloader" or "DA") =>
                "هالوضع بيعطي رقم الشريحة بس، مش اسم الجوال. شوف الموديل على ملصق الجوال أو بعلبته",
            ("Qualcomm", "EDL 9008" or "Dump 900E") =>
                "وضع EDL بيعطي رقم الشريحة بس، مش اسم الجوال",
            ("Apple", _) =>
                "آيفون ما بيبعت موديله قبل ما تكبس «Trust» على الجوال",
            ("Android", "Fastboot") =>
                "ما قدرت اقرأ الاسم من البوتلودر. إذا أدوات ADB لسّا عم تنزل من Google، استنّى شوي وافصل الجوال ورجّع وصله",
            _ when mode.Service =>
                "هالوضع ما بيعطي اسم الجوال",
            _ =>
                "الجوال ما بعت اسمه وهو مقفول. اكبس «اقرأ الموديل»، وإذا ما طلع، شوف الموديل على الملصق أو بعلبته",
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
