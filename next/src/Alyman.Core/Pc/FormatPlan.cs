using System.Globalization;
using System.Text;

namespace Alyman.Core.Pc;

/// <summary>A part of a disk, as the setup of Windows lists it.</summary>
/// <param name="Letter">"C:"; empty when it has none.</param>
public sealed record PlanPartition(int Number, long Bytes, string Letter, PartitionKind Kind);

public enum PartitionKind { Data, Windows, Efi, Reserved, Recovery }

/// <param name="Name">What the disk calls itself.</param>
/// <param name="Gpt">Null when Windows does not say.</param>
/// <param name="External">On USB.</param>
public sealed record PlanDisk(int Number, string Name, long Bytes, bool? Gpt, bool External, IReadOnlyList<PlanPartition> Partitions)
{
    public bool HasWindows => Partitions.Any(p => p.Kind == PartitionKind.Windows);
}

/// <summary>What of this PC decides how Windows 11 Pro goes on it. Null and empty = could not be read.</summary>
/// <param name="Uefi">Windows was started by UEFI, not by a BIOS or its "legacy" mode.</param>
/// <param name="Tpm">20 or 12; 0 when there is none, or it is switched off.</param>
/// <param name="Channel">How this Windows is licensed: "RETAIL", "OEM_DM", "VOLUME_KMSCLIENT"…</param>
/// <param name="BoardKey">What the key in the PC's firmware is for ("Professional"), never the key itself; empty when there is none.</param>
/// <param name="LockedDrives">Drives other than this Windows' own that BitLocker guards.</param>
/// <param name="StorageDriver">A maker's driver between Windows and its disk (Intel RST / VMD, AMD RAID): the setup may not see the disk without it.</param>
public sealed record FormatFacts(
    bool? Uefi,
    int? Tpm,
    bool? SecureBoot,
    double RamGb,
    string Cpu,
    int Build,
    string Edition,
    string Channel,
    bool Activated,
    string BoardKey,
    IReadOnlyList<PlanDisk> Disks,
    IReadOnlyList<string> LockedDrives,
    string StorageDriver);

/// <summary>One line of the disk map, with what is done with it on the setup's own page.</summary>
/// <param name="Wipe">It goes; false: it is left alone.</param>
public sealed record MapLine(int Disk, int Partition, long Bytes, string Letter, string What, bool Wipe);

public sealed record FormatVerdict(Readiness Level, string Text);

/// <summary>
/// The shop's PC before a clean Windows 11 Pro goes on it: what Microsoft's setup would refuse, what the technician has
/// to have at hand, which partitions may be deleted, and what to do in which order. Only Microsoft's own way: nothing
/// here gets round a requirement or a licence. In the rows Warn = has to be solved first, Info = know this before.
/// </summary>
public static class FormatPlan
{
    public const string MediaUrl = "https://www.microsoft.com/software-download/windows11";
    public const string IntelUrl = "https://learn.microsoft.com/windows-hardware/design/minimum/supported/windows-11-supported-intel-processors";
    public const string AmdUrl = "https://learn.microsoft.com/windows-hardware/design/minimum/supported/windows-11-supported-amd-processors";

    /// <summary>Microsoft asks for 64 GB: a disk sold as 64 GB has a little less.</summary>
    private const long MinDisk = 60_000_000_000;

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    public static string Size(long bytes) => bytes >= 1L << 30
        ? (bytes / 1073741824.0).ToString(bytes >= 100L << 30 ? "0" : "0.0", CultureInfo.InvariantCulture) + " GB"
        : Math.Max(bytes > 0 ? 1 : 0, bytes / 1048576).ToString(CultureInfo.InvariantCulture) + " MB";

    public static IReadOnlyList<ReadinessRow> Evaluate(FormatFacts f)
    {
        ArgumentNullException.ThrowIfNull(f);
        var rows = new List<ReadinessRow>();
        const string LtscToo = "أو ضلّ على ويندوز 10 LTSC";

        rows.Add(Windows11Cpu.Supported(f.Cpu) switch
        {
            true => new("cpu", "المعالج", Readiness.Ok, f.Cpu + ": مدعوم بويندوز 11", string.Empty),
            false => new("cpu", "المعالج", Readiness.Warn, f.Cpu + ": مو بقائمة مايكروسوفت لويندوز 11",
                "برنامج التنصيب الرسمي بيرفضه. الحل: معالج أو لوحة أحدث، " + LtscToo),
            null => new("cpu", "المعالج", Readiness.Info, (f.Cpu.Length > 0 ? f.Cpu : "ما انقرأ اسمه") + ": ما قدرت أحكم من اسمه", "تأكد إنه بقائمة مايكروسوفت قبل الفورمات (الرابط تحت)"),
        });

        rows.Add(f.Tpm switch
        {
            20 => new("tpm", "شريحة الأمان TPM 2.0", Readiness.Ok, "موجودة ومفعّلة", string.Empty),
            12 => new("tpm", "شريحة الأمان TPM 2.0", Readiness.Warn, "الموجودة إصدارها 1.2، وويندوز 11 بده 2.0", "شوف بالبيوس إذا فيه خيار 2.0 (Intel: PTT · AMD: fTPM)"),
            0 => new("tpm", "شريحة الأمان TPM 2.0", Readiness.Warn, "مطفية أو مو موجودة", "ادخل البيوس وشغّلها: Intel اسمها PTT، و AMD اسمها fTPM. احفظ، أقلع ويندوز، وارجع افحص هون"),
            _ => new("tpm", "شريحة الأمان TPM 2.0", Readiness.Info, "ما انقرأت", "افتح tpm.msc وشوف: لازم يكون Specification Version = 2.0"),
        });

        var disk = f.Disks.FirstOrDefault(d => d.HasWindows);
        rows.Add(f.Uefi switch
        {
            true => new("uefi", "وضع الإقلاع", Readiness.Ok, "UEFI", string.Empty),
            false => new("uefi", "وضع الإقلاع", Readiness.Warn, "بالوضع القديم (Legacy / CSM)، وويندوز 11 بده UEFI",
                "بعد ما تخلص الحقيبة: ادخل البيوس، طفّي CSM وخلّي الإقلاع UEFI. من بعدها ويندوز الحالي ممكن ما يقلع، فلا تعملها إلا وقت الفورمات"),
            null => new("uefi", "وضع الإقلاع", Readiness.Info, "ما انقرأ", "تأكد من msinfo32: «BIOS Mode» لازم UEFI"),
        });

        rows.Add(f.SecureBoot switch
        {
            true => new("secureboot", "الإقلاع الآمن (Secure Boot)", Readiness.Ok, "مفعّل", string.Empty),
            false => new("secureboot", "الإقلاع الآمن (Secure Boot)", Readiness.Info, "اللوحة بتدعمه بس مطفي", "شغّله من البيوس قبل التنصيب"),
            null when f.Uefi == false => new("secureboot", "الإقلاع الآمن (Secure Boot)", Readiness.Info, "ما بيبيّن بالوضع القديم", "بعد التحويل لـ UEFI شغّله من البيوس"),
            null => new("secureboot", "الإقلاع الآمن (Secure Boot)", Readiness.Info, "ما انقرأ", "شوفه بالبيوس وشغّله قبل التنصيب"),
        });

        if (f.RamGb > 0)
            rows.Add(f.RamGb >= 3.9 ? new("ram", "الرام", Readiness.Ok, f.RamGb.ToString("0.#", CultureInfo.InvariantCulture) + " GB", string.Empty)
                : new("ram", "الرام", Readiness.Warn, f.RamGb.ToString("0.#", CultureInfo.InvariantCulture) + " GB: ويندوز 11 بده 4 على الأقل", "زيد رام"));

        rows.Add(DiskRow(disk));
        if (disk is not null)
        {
            var stay = disk.Partitions.Where(Stays).ToList();
            if (stay.Count > 0 && disk.Gpt != false)
                rows.Add(new("samedisk", "أقسام تانية على نفس القرص", Readiness.Info, string.Join("، ", stay.Select(Describe)) + ": على نفس القرص يلي عليه ويندوز",
                    "بشاشة التقسيم لا تمسّها. والأأمن: انسخ المهم منها على قرص خارجي قبل ما تبلّش"));
            var boot = f.Disks.FirstOrDefault(d => d.Partitions.Any(p => p.Kind == PartitionKind.Efi) && !d.HasWindows && !d.External);
            if (boot is not null && !disk.Partitions.Any(p => p.Kind == PartitionKind.Efi) && f.Uefi == true)
                rows.Add(new("bootdisk", "ملفات الإقلاع", Readiness.Info, "على قرص تاني (القرص " + N(boot.Number) + ") مو على قرص ويندوز",
                    "وقت التنصيب خلّي قرص ويندوز بس موصول، حتى يصير الإقلاع عليه"));
        }

        rows.Add(Licence(f));

        if (f.LockedDrives.Count > 0)
            rows.Add(new("bitlocker", "أقراص مقفولة بـ BitLocker", Readiness.Warn, string.Join("، ", f.LockedDrives) + ": بعد الفورمات ما بتنفتح إلا بمفتاح الاسترداد",
                "قبل الفورمات: كبسة يمين على القرص ← إدارة BitLocker ← احفظ مفتاح الاسترداد (48 رقم) على ورقة أو فلاشة، أو أوقف التشفير"));

        if (f.StorageDriver.Length > 0)
            rows.Add(new("storage", "تعريف القرص", Readiness.Info, f.StorageDriver, "إذا ما بيّن القرص بالتنصيب: «Load driver» ← مجلد Setup-Drivers بالحقيبة"));
        return rows;
    }

    /// <summary>The drivers Windows 11 stops because they are signed the old way (see Drivers\DriverPolicy).</summary>
    public static ReadinessRow OldDrivers(IReadOnlyList<Alyman.Core.Drivers.PolicyDriver> drivers)
    {
        ArgumentNullException.ThrowIfNull(drivers);
        const string Title = "تعاريف قديمة بيوقّفها ويندوز 11";
        var stop = drivers.Where(d => d.Risk).ToList();
        var open = stop.Where(d => d.Replacement.Length == 0 || d.Missing.Count > 0).Select(d => d.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (stop.Count == 0) return new("olddrivers", Title, Readiness.Ok, "ولا واحد: كل تعاريفك بتكمّل عليه", string.Empty);
        if (open.Count == 0) return new("olddrivers", Title, Readiness.Ok, N(stop.Count) + "، وبدائلهن الموقّعة جاهزة وبتنتقل مع الحقيبة", string.Empty);
        return new("olddrivers", Title, Readiness.Info, string.Join("، ", open.Take(4)) + (open.Count > 4 ? " وغيرهن" : string.Empty),
            "قبل ما تعمل الحقيبة: «الكمبيوتر ← جاهزية التفليش ← جهّز البدائل الموقّعة»، وبتنتقل مع الحقيبة. وللدونغلات: أحدث نسخة من موقع شركتها");
    }

    private static ReadinessRow DiskRow(PlanDisk? disk)
    {
        const string Title = "قرص ويندوز";
        if (disk is null) return new("disk", Title, Readiness.Info, "ما انقرأ", "افتح diskmgmt.msc وشوف أي قرص عليه C:");
        string name = "القرص " + N(disk.Number) + " · " + disk.Name + " · " + Size(disk.Bytes);
        if (disk.Bytes is > 0 and < MinDisk) return new("disk", Title, Readiness.Warn, name + ": ويندوز 11 بده 64 GB على الأقل", "بدّله بقرص أكبر");
        if (disk.Gpt != false) return new("disk", Title, Readiness.Ok, name + (disk.Gpt == true ? " · GPT" : string.Empty), string.Empty);
        var stay = disk.Partitions.Where(Stays).ToList();
        return stay.Count == 0
            ? new("disk", Title, Readiness.Info, name + ": نوعه MBR، وويندوز 11 بده GPT", "بشاشة التقسيم امسح كل أقسام هالقرص (ما عليه غير ويندوز)، والتنصيب بيعمله GPT لحاله")
            : new("disk", Title, Readiness.Warn, name + ": نوعه MBR، وعليه كمان " + string.Join("، ", stay.Select(Describe)),
                "ويندوز 11 بده GPT، يعني كل أقسام هالقرص رح تنمسح: انسخ هالأقسام على قرص تاني أول. أو حوّله بلا مسح بأداة مايكروسوفت mbr2gpt");
    }

    private static ReadinessRow Licence(FormatFacts f)
    {
        const string Title = "رخصة Windows 11 Pro";
        bool pro = f.Edition.StartsWith("Professional", StringComparison.OrdinalIgnoreCase);
        bool volume = f.Channel.StartsWith("VOLUME", StringComparison.OrdinalIgnoreCase);
        if (f.BoardKey.Contains("Professional", StringComparison.OrdinalIgnoreCase))
            return new("licence", Title, Readiness.Ok, "مفتاح Pro أصلي محفوظ باللوحة: ويندوز 11 برو بيتفعّل لحاله بعد النت", string.Empty);
        if (pro && f.Activated && !volume)
            return new("licence", Title, Readiness.Ok, "ويندوز الحالي Pro ومفعّل: رخصته مربوطة بهالكمبيوتر، وويندوز 11 برو بيتفعّل عليه بعد النت",
                "بالتنصيب اختار «I don't have a product key» و Windows 11 Pro. وقبل الفورمات اربط الرخصة بحساب مايكروسوفت: الإعدادات ← التنشيط");
        string now = f.Edition.Equals("IoTEnterpriseS", StringComparison.OrdinalIgnoreCase) || f.Edition.Equals("EnterpriseS", StringComparison.OrdinalIgnoreCase)
            ? "رخصة ويندوز الحالي (LTSC) ما بتفعّل Windows 11 Pro" : volume ? "رخصة ويندوز الحالي (Volume) ما بتنتقل لـ Windows 11 Pro"
            : f.BoardKey.Length > 0 ? "المفتاح يلي باللوحة لنسخة " + f.BoardKey + "، مو Pro" : "ما في رخصة Pro على هالكمبيوتر";
        return new("licence", Title, Readiness.Info, now, "جهّز مفتاح Windows 10/11 Pro أصلي قبل الفورمات (بيتفعّل فيه ويندوز 11 برو). من متجر مايكروسوفت أو بيّاع موثوق");
    }

    private static bool Stays(PlanPartition p) => p.Kind == PartitionKind.Data;

    private static string Describe(PlanPartition p) => (p.Letter.Length > 0 ? p.Letter : "قسم " + N(p.Number)) + " (" + Size(p.Bytes) + ")";

    public static FormatVerdict Verdict(IReadOnlyList<ReadinessRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        int stop = rows.Count(r => r.Level == Readiness.Warn), care = rows.Count(r => r.Level == Readiness.Info);
        if (stop > 0) return new(Readiness.Warn, stop == 1 ? "لا تفرمت لسّا: في شغلة لازم تنحل قبل" : "لا تفرمت لسّا: في " + N(stop) + " شغلات لازم تنحل قبل");
        return care > 0 ? new(Readiness.Info, "الكمبيوتر بيقبل ويندوز 11 برو. بس اقرأ الملاحظات الصفرا قبل ما تبلّش") : new(Readiness.Ok, "الكمبيوتر جاهز لويندوز 11 برو");
    }

    /// <summary>Every partition of every disk, with what happens to it. A disk that has to become GPT loses all of them.</summary>
    public static IReadOnlyList<MapLine> Map(FormatFacts f)
    {
        ArgumentNullException.ThrowIfNull(f);
        var lines = new List<MapLine>();
        foreach (var d in f.Disks.OrderBy(d => d.Number))
            foreach (var p in d.Partitions.OrderBy(p => p.Number))
                lines.Add(new MapLine(d.Number, p.Number, p.Bytes, p.Letter, p.Kind switch
                {
                    PartitionKind.Windows => "ويندوز الحالي", PartitionKind.Efi => "إقلاع (EFI)", PartitionKind.Reserved => "محجوز (MSR)",
                    PartitionKind.Recovery => "استرداد (Recovery)", _ => "ملفات",
                }, d.HasWindows && (d.Gpt == false || p.Kind != PartitionKind.Data)));
        return lines;
    }

    public static string MapText(FormatFacts f)
    {
        ArgumentNullException.ThrowIfNull(f);
        var map = Map(f);
        var sb = new StringBuilder();
        sb.AppendLine("خريطة الأقراص (بشاشة التقسيم اعتمد على الحجم والاسم: رقم القرص ممكن يتغيّر هناك)");
        foreach (var d in f.Disks.OrderBy(d => d.Number))
        {
            sb.AppendLine();
            sb.AppendLine("القرص " + N(d.Number) + "  " + d.Name + "  " + Size(d.Bytes) + (d.HasWindows ? "  <== قرص ويندوز" : d.External ? "  (خارجي: لا تلمسه)" : "  (لا تلمسه)"));
            foreach (var l in map.Where(l => l.Disk == d.Number))
                sb.AppendLine("   " + (l.Wipe ? "[امسحه]     " : "[لا تلمسه]  ") + "Partition " + N(l.Partition) + "  " + Size(l.Bytes) + "  " + l.Letter + "  " + l.What);
        }
        return sb.ToString();
    }

    /// <summary>What to do, in order: before, while and after Windows is installed.</summary>
    public static IReadOnlyList<(string When, IReadOnlyList<string> Steps)> Steps { get; } =
    [
        ("قبل الفورمات",
        [
            "حلّ كل سطر أحمر بالفحص، واقرأ الأصفر",
            "جهّز مفتاح Windows 10/11 Pro أصلي (إلا إذا الفحص قال إنه بيتفعّل لحاله)",
            "اعمل الحقيبة على هارد أو فلاشة، واستنّى لتشوف «صار فيك تفرمت»",
            "برامج البوكسات يلي رخصتها مربوطة بالكمبيوتر: سجّل خروج أو Deactivate من جوّاها، وخود كلمات السر",
            "المتصفح: تأكد إنه مزامن بحسابك (كلمات السر والمفضلة ما بتجي مع الحقيبة)",
            "على فلاشة تانية (8 GB أو أكتر) اعمل فلاشة ويندوز 11 من موقع مايكروسوفت. الأداة بتمسح الفلاشة كلها، فلا تستعمل فلاشة الحقيبة",
        ]),
        ("وقت الفورمات",
        [
            "اطفي الكمبيوتر، وشلح الحقيبة وكل هارد تاني بتقدر تشلحه",
            "أقلع من فلاشة ويندوز بوضع UEFI (زر قائمة الإقلاع: F12 أو F11 أو F8 حسب اللوحة)",
            "اختار Windows 11 Pro، وبعدها «Custom»",
            "امسح أقسام ويندوز القديم بس حسب خريطة الأقراص (مكتوبة كمان بالحقيبة)، واختار المساحة الفاضية وكمّل",
            "إذا وقّف عند النت لأن الكرت بلا تعريف: وصّل الحقيبة ← «Install driver» ← مجلد Setup-Drivers",
        ]),
        ("بعد الفورمات",
        [
            "وصّل الحقيبة، افتح مجلدها، شغّل ALYMAN.exe واكبس «ركّب المحل»: بيركّب البرنامج على C: ويرجّع الشغل والتعاريف والملفات",
            "إذا ويندوز منع ALYMAN.exe أو أداة تفليش: أمان ويندوز ← التحكم بالتطبيقات والمتصفح ← Smart App Control ← مطفأ. قرارك إنت، وبالإصدار الجديد فيك ترجع تشغّله",
            "أعد التشغيل، وخلّي Windows Update يخلص كل تحديثاته، وبعدها «تعاريف الكمبيوتر» ← «افحص التعاريف»",
            "افتح «برامج المحل» واكبس «نصّب المحدد»: البرامج يلي كانت عندك بترجع من مواقعها الرسمية. وأدوات البوكسات نزّلها من حسابك (القائمة بملف Programs.txt)",
            "جرّب جوال بكل وضع بتشتغل عليه",
            "خلّي الحقيبة شهر على الأقل قبل ما تمسحها",
        ]),
    ];
}
