using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Alyman.Core.Pc;

namespace Alyman.Core.Link;

/// <summary>A phone that is plugged in: what it is and whether its driver works. Never whose it is.</summary>
public sealed record LinkPhone(string Label, string Model, int Code, string Port);

/// <summary>A maker's driver ALYMAN keeps, and what another program put in its place.</summary>
public sealed record LinkSwap(string Key, string Label, string Kept, string Now);

/// <summary>A maker's driver package that is not on this PC.</summary>
public sealed record LinkFamily(string Key, string Title, string Detail, bool CanInstall);

/// <summary>What ALYMAN knows about the PC and itself at this moment.</summary>
public sealed record LinkFacts
{
    public string Version { get; init; } = string.Empty;
    public string Windows { get; init; } = string.Empty;
    public string UpdateWords { get; init; } = string.Empty;
    /// <summary>A newer version waits for a restart.</summary>
    public string? UpdateReady { get; init; }
    public bool AutoHeal { get; init; } = true;
    /// <summary>Flashing tools that run now: ALYMAN touches no driver while they do.</summary>
    public IReadOnlyList<string> FlashTools { get; init; } = [];
    public string? Job { get; init; }
    public bool AdbReady { get; init; } = true;
    /// <summary>What is wrong with the weekly copy of the shop, in a few words; empty when nothing is.</summary>
    public string Backup { get; init; } = string.Empty;
    /// <summary>Drivers that Windows' driver policy stops or will stop; empty when there are none.</summary>
    public string OldDrivers { get; init; } = string.Empty;
    public IReadOnlyList<LinkPhone> Phones { get; init; } = [];
    public IReadOnlyList<DeviceProblem> Problems { get; init; } = [];
    public IReadOnlyList<NeededDriver> Needs { get; init; } = [];
    public IReadOnlyList<LinkSwap> Swaps { get; init; } = [];
    public IReadOnlyList<string> MissingModes { get; init; } = [];
    public IReadOnlyList<LinkFamily> Families { get; init; } = [];
    public (int Count, long WorstMs, int WhileWorking) Stalls { get; init; }
    public IReadOnlyList<LogNote> Notes { get; init; } = [];
    /// <summary>Parts that could not be read this time.</summary>
    public IReadOnlyList<string> Unread { get; init; } = [];
}

/// <summary>One of ALYMAN's own repairs, as Claude may ask for it and as the technician is asked about it.</summary>
/// <param name="Task">The job it starts (see Bridge); "update" is the program's own update.</param>
public sealed record LinkFix(string Id, string Title, string Task, string Arg = "", string Warning = "", bool Restart = false);

/// <summary>Turns the facts into one short text for Claude, and into the list of repairs that fit them.</summary>
public static class LinkReport
{
    private static string N(long n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>A short name for a device or phone that says nothing about it: its USB ID holds the phone's serial number.</summary>
    public static string Tag(string id) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id.ToUpperInvariant())))[..6];

    /// <summary>One line, no control characters, not longer than <paramref name="max"/>: names come from devices and other programs.</summary>
    public static string Line(string? s, int max = 90)
    {
        if (string.IsNullOrWhiteSpace(s)) return string.Empty;
        var sb = new StringBuilder(Math.Min(s.Length, max) + 1);
        foreach (char c in s.Trim())
        {
            if (sb.Length >= max) { sb.Append('…'); break; }
            sb.Append(char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c);
        }
        return sb.ToString();
    }

    /// <summary>A phone may carry its owner's name: its kind is told instead.</summary>
    private static string NameOf(DeviceProblem p) => p.Phone?.Label is { Length: > 0 } l ? l : Line(p.Name) is { Length: > 0 } n ? n : "جهاز بلا اسم";

    /// <summary>"USB\VID_0E8D&amp;PID_0003": the kind of device, without the serial behind it.</summary>
    private static string Kind(string instanceId)
    {
        string[] parts = instanceId.Split('\\');
        return Line(parts.Length > 1 ? parts[0] + "\\" + parts[1] : parts[0], 70);
    }

    /// <summary>The repairs that fit what is wrong now.</summary>
    public static IReadOnlyList<LinkFix> Offers(LinkFacts f)
    {
        ArgumentNullException.ThrowIfNull(f);
        var list = new List<LinkFix>();
        var real = f.Problems.Where(p => p.Minor is null).ToList();
        if (real.Count > 0) list.Add(new("devices", "إصلاح كل الأجهزة يلي فيها مشكلة (" + N(real.Count) + ")", "pc.heal"));
        list.AddRange(real.Select(p => new LinkFix("device:" + Tag(p.InstanceId), "إصلاح تعريف: " + NameOf(p), "pc.heal", p.InstanceId)));
        list.AddRange(f.Swaps.Select(s => new LinkFix("guard:" + Tag(s.Key), "ترجيع التعريف المحفوظ: " + Line(s.Label), "guard.restore", s.Key)));
        if (f.MissingModes.Count > 0) list.Add(new("modes", "تجهيز تعاريف أوضاع الجوال الناقصة (" + N(f.MissingModes.Count) + ")", "modes.prepare"));
        list.AddRange(f.Families.Where(x => x.CanInstall).Select(x => new LinkFix("driver:" + x.Key, "تنصيب: " + Line(x.Title), "driver.install", x.Key)));
        if (!f.AdbReady) list.Add(new("adb", "تنزيل أدوات ADB و Fastboot من Google", "tools.install"));
        if (f.UpdateReady is { } v) list.Add(new("update", "إعادة تشغيل اليمان على النسخة الجديدة " + v, "update"));
        return list;
    }

    /// <summary>ALYMAN's general repairs: always there, whatever is wrong.</summary>
    public static IReadOnlyList<LinkFix> General { get; } =
        RepairTool.All.Select(t => new LinkFix("repair:" + t.Key, t.Title, "repair", t.Key, t.Warning, t.NeedsRestart)).ToList();

    /// <summary>
    /// The repairs with these ids, in the order they should run (ALYMAN's own restart last), and the ids that are not
    /// known (or no longer: the device was repaired or unplugged).
    /// </summary>
    public static (IReadOnlyList<LinkFix> Fixes, IReadOnlyList<string> Unknown) Choose(LinkFacts f, IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var all = Offers(f).Concat(General).ToList();
        var chosen = new List<LinkFix>();
        var unknown = new List<string>();
        foreach (string id in ids.Select(i => i.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (all.Find(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is { } fix) chosen.Add(fix);
            else unknown.Add(Line(id, 40));
        }
        // all devices at once: each of them alone would only do it twice
        if (chosen.Exists(x => x.Id == "devices")) chosen.RemoveAll(x => x.Id.StartsWith("device:", StringComparison.Ordinal));
        return (chosen.OrderBy(x => x.Task == "update").ToList(), unknown);
    }

    public static string Text(LinkFacts f)
    {
        ArgumentNullException.ThrowIfNull(f);
        var sb = new StringBuilder();
        void L(string s) => sb.Append(s).Append('\n');
        L("ALYMAN v" + f.Version + " · " + f.Windows);
        L("التحديث: " + (f.UpdateReady is { } v ? "نسخة " + v + " جاهزة وبتشتغل بعد إعادة تشغيل اليمان [update]" : f.UpdateWords));
        L("تعريف تلقائي: " + (f.AutoHeal ? "شغّال" : "مطفي") + (f.Job is { } j ? " · مهمة شغّالة هلّق: " + Line(j) : string.Empty));
        if (f.FlashTools.Count > 0) L("وضع الهدوء: " + Line(string.Join("، ", f.FlashTools)) + " شغّالة، فالإصلاحات موقوفة لحد ما تتسكّر");

        L(f.Phones.Count == 0 ? "الجوالات الموصولة: ولا واحد" : "الجوالات الموصولة:");
        foreach (var p in f.Phones.Take(8))
            L("- " + Line(p.Label) + (p.Model.Length > 0 ? " · " + Line(p.Model, 40) : string.Empty) + (p.Port.Length > 0 ? " · " + p.Port : string.Empty)
              + (p.Code == 0 ? " · التعريف شغّال" : " · التعريف فيه مشكلة، رمز " + N(p.Code)));

        var real = f.Problems.Where(p => p.Minor is null).ToList();
        int minor = f.Problems.Count - real.Count;
        L(real.Count == 0 ? "أجهزة فيها مشكلة: ولا واحد" : "أجهزة فيها مشكلة (" + N(real.Count) + "):");
        foreach (var p in real.Take(15))
        {
            L("- [device:" + Tag(p.InstanceId) + "] " + NameOf(p) + " · " + Kind(p.InstanceId) + " · رمز " + N(p.Code) + ": " + p.Meaning
              + (p.Blocked is { } b ? " · " + Line(b.Title, 160) + ": " + Line(b.Why, 220) : p.Fix.Length > 0 ? " ← " + p.Fix : string.Empty));
        }
        if (real.Count > 15) L("- وكمان " + N(real.Count - 15));
        if (minor > 0) L("تنبيهات خفيفة ما بتأثر على الشغل: " + N(minor));

        if (f.Needs.Count > 0)
        {
            L("أجهزة جرّبت لحالي وما لقيت تعريفها:");
            foreach (var n in f.Needs.Take(8))
                L("- " + (n.Mode.Length > 0 ? Line(n.Mode) : Line(n.Name)) + " · " + Kind(n.Hw.Count > 0 ? n.Hw[0] : n.Id) + " · " + Line(n.State, 60) + " · " + n.At.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }
        if (f.Swaps.Count > 0)
        {
            L("تعاريف بدّلها برنامج تاني:");
            foreach (var s in f.Swaps.Take(8)) L("- [guard:" + Tag(s.Key) + "] " + Line(s.Label) + ": كان " + Line(s.Kept) + "، صار " + Line(s.Now));
        }
        if (f.MissingModes.Count > 0) L("أوضاع جوال تعريفها مو جاهز [modes]: " + string.Join("، ", f.MissingModes.Take(12).Select(m => Line(m, 50))) + (f.MissingModes.Count > 12 ? "، وكمان " + N(f.MissingModes.Count - 12) : string.Empty));
        if (f.Families.Count > 0) L("تعاريف شركات مو منصّبة (بتلزم بس إذا بدك تشتغل على جوالاتها): " + string.Join("، ", f.Families.Select(x => Line(x.Title, 50) + (x.CanInstall ? " [driver:" + x.Key + "]" : string.Empty))));
        if (!f.AdbReady) L("أدوات ADB و Fastboot مو موجودة [adb]");
        if (f.OldDrivers.Length > 0) L("تعاريف موقّعة بالطريقة القديمة، " + Line(f.OldDrivers, 420) + " (البدائل الموقّعة من «جاهزية التفليش» بالبرنامج، بإيد الفنّي)");
        if (f.Backup.Length > 0) L("نسخة بيانات المحل: " + Line(f.Backup, 80) + " (من صفحة «نسخة المحل» بالبرنامج، بإيد الفنّي)");

        L("تعليق الكمبيوتر (آخر 7 أيام): " + (f.Stalls.Count == 0 ? "ولا مرة" : N(f.Stalls.Count) + " مرة، أطولها " + N(f.Stalls.WorstMs) + " ms، منها " + N(f.Stalls.WhileWorking) + " واليمان عم يشتغل"));
        L(f.Notes.Count == 0 ? "أخطاء وتحذيرات اليمان (آخر يومين): ولا وحدة" : "أخطاء وتحذيرات اليمان (آخر يومين):");
        foreach (var n in f.Notes) L("- " + n.Last.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture) + " " + (n.Error ? "خطأ" : "تحذير") + (n.Count > 1 ? " ×" + N(n.Count) : string.Empty) + ": " + Line(n.Text, 220));
        if (f.Unread.Count > 0) L("ما انقرأ هالمرة: " + string.Join("، ", f.Unread));

        var offers = Offers(f);
        L(string.Empty);
        // one device or one maker's package alone: its id stands beside it above
        var whole = offers.Where(x => !x.Id.StartsWith("device:", StringComparison.Ordinal) && !x.Id.StartsWith("driver:", StringComparison.Ordinal)).ToList();
        L(whole.Count == 0 ? "إصلاحات مقترحة: ما في شي لازم" : "إصلاحات مقترحة:");
        foreach (var x in whole) L("- " + x.Id + ": " + x.Title);
        L("إصلاحات عامة (بس إذا المشكلة بتخصّها): " + string.Join("، ", General.Select(g => g.Id + " (" + g.Title + ")")));
        return sb.ToString().TrimEnd('\n');
    }
}
