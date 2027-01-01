using System.Globalization;
using System.Text.RegularExpressions;

namespace Alyman.Core.Phone;

/// <summary>
/// A Samsung firmware build ID, e.g. "S928BXXU3AXH1", read from its last six characters:
/// update type (U, S…), binary / bootloader revision (the "bit": no firmware with a lower one can be flashed),
/// Android upgrade letter (A = the version it shipped with, B = one upgrade…), year, month and build.
/// </summary>
/// <param name="Year">0 when the letter for it is not known: R is 2018 and Z is 2026, and Samsung has not said what follows.</param>
public sealed record SamsungFirmware(string Build, string Region, char UpdateType, int Binary, char Upgrade, int Year, int Month, char Number)
{
    /// <summary>"آب 2024" style month and year of the build; empty when the year is not known.</summary>
    public string BuiltOn => Year == 0 ? string.Empty : Months[Month - 1] + " " + Year.ToString(CultureInfo.InvariantCulture);

    private static readonly string[] Months = ["كانون الثاني", "شباط", "آذار", "نيسان", "أيار", "حزيران", "تموز", "آب", "أيلول", "تشرين الأول", "تشرين الثاني", "كانون الأول"];

    /// <summary>
    /// Null when the text is not a Samsung build ID. <paramref name="model"/> (SM-S928B or S928B) lets the region in
    /// between be found; without it the region stays empty.
    /// </summary>
    public static SamsungFirmware? Parse(string? build, string? model = null)
    {
        string b = (build ?? string.Empty).Trim().ToUpperInvariant();
        int slash = b.IndexOf('/', StringComparison.Ordinal);
        if (slash > 0) b = b[..slash];                                  // "PDA/CSC/MODEM/BOOT": the first one is the system
        if (b.Length < 9 || b.Length > 24 || !b.All(char.IsAsciiLetterOrDigit)) return null;
        string tail = b[^6..];
        char type = tail[0], bin = tail[1], upgrade = tail[2], year = tail[3], month = tail[4], number = tail[5];
        if (!char.IsAsciiLetterUpper(type) || !char.IsAsciiLetterOrDigit(bin) || !char.IsAsciiLetterUpper(upgrade)) return null;
        if (month is < 'A' or > 'L') return null;
        int binary = char.IsAsciiDigit(bin) ? bin - '0' : bin - 'A' + 10;   // 9, then A = 10, B = 11…
        string region = string.Empty;
        string m = (model ?? string.Empty).Trim().ToUpperInvariant();
        if (m.StartsWith("SM-", StringComparison.Ordinal)) m = m[3..];
        if (m.Length > 0 && b.StartsWith(m, StringComparison.Ordinal) && b.Length - 6 - m.Length is >= 2 and <= 4)
            region = b[m.Length..^6];
        // another year than 2018 to 2026 counts only when the phone's own model stands before it: then every letter is in its place
        if (year is < 'R' or > 'Z' && region.Length == 0) return null;
        return new SamsungFirmware(b, region, type, binary, upgrade, year is >= 'J' and <= 'Z' ? 2001 + (year - 'A') : 0, month - 'A' + 1, number);
    }
}

/// <summary>One line of the phone's info card. Group: "phone", "system", "security", "storage".</summary>
public sealed record DetailRow(string Group, string Label, string Value);

/// <summary>What the MTP part of the phone says about itself (Windows Portable Devices).</summary>
public sealed record MtpInfo(string Manufacturer, string Model, string FirmwareVersion, string Serial, string FriendlyName, int? Battery, IReadOnlyList<MtpStorage> Storages);

public sealed record MtpStorage(string Name, ulong Capacity, ulong Free);

/// <summary>Builds the info card from every source that answered, and says what no source can give without unlocking.</summary>
public static partial class PhoneDetails
{
    [GeneratedRegex(@"^[0-9]{14,16}$", RegexOptions.CultureInvariant)]
    private static partial Regex Imei();

    /// <summary>Printable text, at most 64 characters (a phone name may be in Arabic; the page shows it as text only).</summary>
    private static string Show(string? s)
    {
        string t = new string((s ?? string.Empty).Where(c => !char.IsControl(c)).ToArray()).Trim();
        return t.Length > 64 ? t[..64] : t;
    }

    /// <summary>Kept left to right inside Arabic text ("512 GB", not "GB 512"): Unicode isolate marks, no markup.</summary>
    public static string Ltr(string s) => "\u2066" + s + "\u2069";

    /// <summary>"118.5 GB" from bytes.</summary>
    public static string Size(ulong bytes)
    {
        double gb = bytes / 1_000_000_000.0;   // as the phone itself counts (decimal)
        return gb >= 1 ? gb.ToString(gb >= 100 ? "0" : "0.0", CultureInfo.InvariantCulture) + " GB"
                       : (bytes / 1_000_000.0).ToString("0", CultureInfo.InvariantCulture) + " MB";
    }

    /// <param name="mtp">From the phone's MTP part; null when it is not in file-transfer mode or did not answer.</param>
    /// <param name="devcon">Samsung's AT+DEVCONINFO fields (MN, VER, PRD, SN, IMEI…); empty when there is no answer.</param>
    public static IReadOnlyList<DetailRow> Build(MtpInfo? mtp, IReadOnlyDictionary<string, string>? devcon)
    {
        var rows = new List<DetailRow>();
        var d = devcon ?? new Dictionary<string, string>();
        void Add(string group, string label, string? value)
        {
            string v = (value ?? string.Empty).Trim();
            if (v.Length > 0 && !rows.Exists(r => r.Label == label)) rows.Add(new DetailRow(group, label, v));
        }

        string model = Show(d.GetValueOrDefault("MN")) is { Length: > 0 } mn ? mn : Show(mtp?.Model);
        Add("phone", "الشركة", Show(mtp?.Manufacturer));
        Add("phone", "الموديل", model);
        Add("phone", "اسم الجوال", Show(mtp?.FriendlyName) != model ? Show(mtp?.FriendlyName) : null);
        Add("phone", "الرقم التسلسلي", Show(d.GetValueOrDefault("SN")) is { Length: > 0 } sn ? sn : Show(mtp?.Serial));
        string imei = (d.GetValueOrDefault("IMEI") ?? string.Empty).Trim();
        Add("phone", "IMEI", Imei().IsMatch(imei) ? imei : null);
        if (mtp?.Battery is int bat and >= 0 and <= 100) Add("phone", "البطارية", bat.ToString(CultureInfo.InvariantCulture) + "%");

        // MTP's "firmware version" on Android is the Android version itself ("14", "17")
        string android = Show(mtp?.FirmwareVersion);
        if (android.Length is > 0 and <= 6 && android.All(c => char.IsAsciiDigit(c) || c == '.')) Add("system", "أندرويد", android);
        else Add("system", "نسخة النظام (MTP)", android);
        string ver = (d.GetValueOrDefault("VER") ?? string.Empty).Trim();
        var fw = SamsungFirmware.Parse(ver, model);
        if (fw is not null)
        {
            Add("system", "نسخة النظام", fw.Build);
            Add("system", "تاريخ بناء النظام", fw.BuiltOn);
            Add("security", "Binary (البت): أقل نسخة بتقدر تفلّشها", fw.Binary.ToString(CultureInfo.InvariantCulture));
            Add("system", "ترقيات أندرويد الكبيرة", fw.Upgrade == 'A' ? "ولا وحدة (نفس نسخة الشراء)" : (fw.Upgrade - 'A').ToString(CultureInfo.InvariantCulture));
        }
        else Add("system", "نسخة النظام", Show(ver.Split('/')[0]));
        Add("system", "المنطقة (CSC)", Show(d.GetValueOrDefault("PRD")) is { Length: > 0 } prd ? prd : fw?.Region);
        string user = (d.GetValueOrDefault("USER") ?? string.Empty).Trim();
        if (user.Length > 0) Add("security", "المستخدم الحالي", user.Equals("OWNER", StringComparison.OrdinalIgnoreCase) ? "المالك" : Show(user));
        string con = (d.GetValueOrDefault("CON") ?? string.Empty).Trim();
        if (con.Length > 0) Add("security", "منافذ USB المفتوحة", Show(con.Replace(',', ' ')));

        foreach (var s in mtp?.Storages ?? [])
            if (s.Capacity > 0)
                Add("storage", Show(s.Name) is { Length: > 0 } n ? "التخزين: " + n : "التخزين",
                    "الكل " + Ltr(Size(s.Capacity)) + " · الفاضي " + Ltr(Size(Math.Min(s.Free, s.Capacity))));
        return rows;
    }

    /// <summary>What the card cannot show, and where it is.</summary>
    public static IReadOnlyList<string> Missing(IReadOnlyList<DetailRow> rows, bool mtpAnswered, bool modemAnswered)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var notes = new List<string>();
        if (!mtpAnswered)
            notes.Add("الجوال مش بوضع «نقل الملفات» (MTP)، أو مقفول: افتح القفل واختار «نقل الملفات» من إشعار USB لتطلع البطارية والتخزين ونسخة أندرويد");
        if (!modemAnswered)
            notes.Add("منفذ المودم ما ردّ: نسخة النظام والبت والمنطقة بتطلع لسامسونج بس، ولما الجوال يرد على سؤال القراءة");
        notes.Add("رقعة الأمان (Security Patch) بالتاريخ الدقيق ما بيبعتها الجوال بـ MTP. بتطلع من «بطاقة الجوال» إذا «تصحيح USB» مفعّل");
        if (rows.Count == 0) notes.Insert(0, "ما ردّ الجوال بأي معلومة");
        return notes;
    }
}
