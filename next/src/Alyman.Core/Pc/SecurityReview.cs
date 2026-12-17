using System.Text.RegularExpressions;

namespace Alyman.Core.Pc;

/// <summary>What a Defender detection most likely is, for a phone-repair bench.</summary>
public enum ThreatKind
{
    /// <summary>Real malware by its type (Trojan, Backdoor, Ransom, a password stealer, a miner…), found by a signature.</summary>
    Danger,
    /// <summary>A malware type, but found by Defender's machine learning (!ml): often a packed flashing tool, sometimes real.</summary>
    Suspect,
    /// <summary>A remote-control or monitoring program: fine if the owner installed it, dangerous if nobody did.</summary>
    Remote,
    /// <summary>A hacking or cracking tool, a keygen or an activator: what flashing and unlock tools are usually called.</summary>
    ShopTool,
    /// <summary>Unwanted software (adware, bundlers, toolbars).</summary>
    Unwanted,
}

/// <summary>One Defender detection, as read from Windows.</summary>
/// <param name="Active">Defender itself still counts the threat as active (MSFT_MpThreat.IsActive).</param>
/// <param name="Present">Those of <paramref name="Files"/> that are still on disk now.</param>
public sealed record Detection(string Name, int Severity, string Status, DateTime? At, IReadOnlyList<string> Files,
    bool Active = false, IReadOnlyList<string>? Present = null)
{
    public IReadOnlyList<string> StillThere => Present ?? [];
}

/// <summary>A detection explained: what it is, how sure, and what to do.</summary>
public sealed record ThreatVerdict(ThreatKind Kind, string Title, string Advice);

/// <summary>A remote-control program found on the PC.</summary>
public sealed record RemoteProgram(string Product, string Service, bool Running, bool StartsWithWindows);

/// <summary>A Defender exclusion and whether it is a red flag.</summary>
public sealed record ExclusionCheck(string Value, string Kind, bool Risky, string Why);

/// <summary>
/// Reads Defender's own names ("Type:Platform/Family.Variant!Suffix") the way a technician needs them: flashing and
/// unlock tools are called HackTool or PUA and are usually what the shop put there on purpose, while Trojan,
/// Backdoor, Ransom or a password stealer are never a tool. Read-only advice; nothing is changed or restored.
/// </summary>
public static partial class SecurityReview
{
    [GeneratedRegex(@"^(?<type>[A-Za-z]+):(?<rest>[^!]*)(?:!(?<suffix>[A-Za-z0-9]+))?$", RegexOptions.CultureInvariant)]
    private static partial Regex ThreatName();

    private static readonly HashSet<string> DangerTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Trojan", "TrojanDownloader", "TrojanDropper", "TrojanSpy", "TrojanClicker", "TrojanProxy", "TrojanNotifier",
        "Backdoor", "Ransom", "Worm", "Virus", "Spyware", "PWS", "Exploit", "Rootkit", "DDoS", "Dropper", "Spammer",
        "VirTool", "Behavior", "CoinMiner", "Constructor", "Joke",
    };

    private static readonly HashSet<string> ShopTypes = new(StringComparer.OrdinalIgnoreCase) { "HackTool", "Tool", "RiskTool" };
    private static readonly HashSet<string> UnwantedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "PUA", "PUADlManager", "PUAMiner", "PUAAdvertising", "PUABundler", "Program", "App", "Adware", "BrowserModifier", "SoftwareBundler",
    };
    private static readonly HashSet<string> RemoteTypes = new(StringComparer.OrdinalIgnoreCase) { "RemoteAccess", "MonitoringTool" };

    /// <summary>Suffixes Defender gives to detections made by machine learning, not by a signature of a known file.</summary>
    private static readonly HashSet<string> LearnedSuffixes = new(StringComparer.OrdinalIgnoreCase) { "ml", "MTB", "rfn", "pz", "cl", "bit" };

    /// <summary>A file in one of these places runs or arrives by itself: a detection there is taken more seriously.</summary>
    private static bool AutoStartPlace(string path) =>
        path.Contains(@"\Start Menu\Programs\Startup", StringComparison.OrdinalIgnoreCase)
        || path.Contains(@"\Windows\Tasks", StringComparison.OrdinalIgnoreCase)
        || path.Contains(@"\Windows\System32\Tasks", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("regkey:", StringComparison.OrdinalIgnoreCase)
        || path.Contains(@"\CurrentVersion\Run", StringComparison.OrdinalIgnoreCase);

    /// <summary>Defender writes resources as "file:_C:\…", "regkey:_HKLM\…", "process:_pid:…"; the plain part, for showing.</summary>
    public static string ResourcePath(string? resource)
    {
        string r = (resource ?? string.Empty).Trim();
        int at = r.IndexOf(":_", StringComparison.Ordinal);
        return at is > 0 and < 12 ? r[(at + 2)..] : r;
    }

    public static ThreatVerdict Judge(Detection d)
    {
        ArgumentNullException.ThrowIfNull(d);
        var m = ThreatName().Match(d.Name.Trim());
        string type = m.Success ? m.Groups["type"].Value : string.Empty;
        string rest = m.Success ? m.Groups["rest"].Value : d.Name;
        string suffix = m.Success ? m.Groups["suffix"].Value : string.Empty;
        bool learned = LearnedSuffixes.Contains(suffix);
        bool miner = rest.Contains("CoinMiner", StringComparison.OrdinalIgnoreCase) || type.Equals("PUAMiner", StringComparison.OrdinalIgnoreCase);
        bool autoStart = d.Files.Any(f => AutoStartPlace(f));
        bool activator = rest.Contains("KMS", StringComparison.OrdinalIgnoreCase) || rest.Contains("Activator", StringComparison.OrdinalIgnoreCase);

        if (miner)
            return new(ThreatKind.Danger, "برنامج تعدين عملات مخفي",
                "بيشتغل بالسر وبيستهلك المعالج والكهربا. احذفه، وشوف شو كان آخر برنامج نزّلته قبله.");
        if (RemoteTypes.Contains(type))
            return new(ThreatKind.Remote, "برنامج تحكّم عن بعد أو مراقبة",
                "إذا إنت ركّبته وبتعرفه، ما في مشكلة. إذا ما حدا منكم ركّبه، فهو خطر: افصل الإنترنت، شيله، وغيّر كلمات السر من جهاز تاني.");
        // a file infector (Virus:…, e.g. Floxif, Sality, Ramnit) writes itself into other programs: one clean-up is not enough
        if (type.Equals("Virus", StringComparison.OrdinalIgnoreCase))
            return new(ThreatKind.Danger, "فيروس بيعدي ملفات البرامج (" + FamilyOf(rest) + ")",
                "هاد الفيروس بيلزق حاله بملفات البرامج (exe و dll) يلي بتشتغل، فممكن يكون عدّى أدوات تانية. اعمل فحص «Microsoft Defender Offline» (بيفحص قبل ما يقلع ويندوز)، بعدين فحص كامل. احذف مجلد الأداة يلي إجا منها ونزّلها من موقعها الرسمي. ولا تنسخ أدوات لفلاشة أو لحقيبة النقل قبل ما يتنضّف الكمبيوتر.");
        if (DangerTypes.Contains(type) && (!learned || autoStart || d.Severity >= 5))
            return new(ThreatKind.Danger, "برنامج ضار حقيقي (" + type + ")",
                "هاد مش أداة محل. خلّي Defender يشيله، وافحص الكمبيوتر فحص كامل. إذا كان معه تحكّم عن بعد، غيّر كلمات السر من جهاز تاني."
                + (autoStart ? " وكان مركّب حاله ليقلع مع ويندوز." : string.Empty));
        if (DangerTypes.Contains(type))
            return new(ThreatKind.Suspect, "مشكوك فيه: كشف آلي (" + type + " !" + suffix + ")",
                "Defender ما لقى بصمة فيروس معروف، بس الملف تصرّفه مريب (هاد كتير بيصير مع أدوات التفليش المضغوطة). إذا الملف أداة محل نزّلتها من موقعها الرسمي، غالباً إنذار كاذب. إذا ما بتعرف مصدره، احذفه.");
        if (ShopTypes.Contains(type))
            return new(ThreatKind.ShopTool, activator ? "أداة تفعيل ويندوز أو أوفيس" : "أداة اختراق أو كراك (" + type + ")",
                activator
                    ? "أدوات التفعيل غير الرسمية كتير منها بتجي معها برامج ضارة. الأفضل ترخيص رسمي."
                    : "هيك بيسمّي Defender أغلب أدوات التفليش وفك القفل والكراكات. إذا إنت حاططها ومن مصدر موثوق، عادي. إذا كانت كراك، انتبه: الكراكات أكتر شي بيجي معه فيروسات.");
        if (UnwantedTypes.Contains(type))
            return new(ThreatKind.Unwanted, "برنامج غير مرغوب (" + type + ")",
                "مش فيروس، بس برامج إعلانات أو مرفقات بتنزل مع برامج تانية. شيله من «التطبيقات» إذا ما بتحتاجه.");
        return new(ThreatKind.Suspect, "نوع مش معروف", "شوف اسم الملف ومكانه، وإذا ما بتعرفه احذفه.");
    }

    /// <summary>"Floxif" from "Win32/Floxif.H".</summary>
    private static string FamilyOf(string rest)
    {
        string f = rest.Contains('/', StringComparison.Ordinal) ? rest[(rest.IndexOf('/', StringComparison.Ordinal) + 1)..] : rest;
        int dot = f.IndexOf('.', StringComparison.Ordinal);
        return (dot > 0 ? f[..dot] : f).Trim();
    }

    /// <summary>
    /// Real malware that is still there: Defender counts it active, or one of its files is still on disk. While any is,
    /// nothing is copied off this PC (the shop kit), so it cannot travel to the next one. Machine-learning guesses
    /// ("Suspect"), shop tools and unwanted programs never block.
    /// </summary>
    public static IReadOnlyList<Detection> ActiveInfections(IEnumerable<Detection> detections)
    {
        ArgumentNullException.ThrowIfNull(detections);
        return detections.Where(d => Judge(d).Kind == ThreatKind.Danger && (d.Active || d.StillThere.Count > 0)).ToList();
    }

    /// <summary>Defender's ThreatStatusID in words.</summary>
    public static string StatusWords(int status) => status switch
    {
        1 => "انكشف وما انعمل شي",
        2 => "انشال",
        3 => "بالحجر الصحي",
        4 => "انحذف",
        5 => "مسموح (إنت سمحتله)",
        6 => "انمنع",
        102 => "فشل وضعه بالحجر",
        103 => "فشل حذفه",
        104 => "فشل السماح فيه",
        105 => "ما كمل",
        107 => "فشل منعه",
        _ => "مش معروف",
    };

    public static string SeverityWords(int severity) => severity switch
    {
        1 => "منخفض",
        2 => "متوسط",
        4 => "عالي",
        5 => "خطير",
        _ => "مش معروف",
    };

    // ---------- exclusions ----------

    /// <summary>
    /// An exclusion that hides much more than one tool's folder is a red flag: malware adds such exclusions to hide.
    /// A whole drive, the user's or Windows folders, Temp, Downloads, AppData, or a common extension such as .exe.
    /// </summary>
    public static ExclusionCheck CheckExclusion(string value, string kind)
    {
        string v = (value ?? string.Empty).Trim();
        string lower = v.ToLowerInvariant().TrimEnd('\\');
        bool risky = kind switch
        {
            "extension" => lower.TrimStart('.', '*') is "exe" or "dll" or "bat" or "cmd" or "ps1" or "vbs" or "js" or "scr" or "msi",
            "process" => lower is "cmd.exe" or "powershell.exe" or "pwsh.exe" or "rundll32.exe" or "regsvr32.exe" or "mshta.exe" or "wscript.exe" or "cscript.exe" or "svchost.exe" or "explorer.exe",
            _ => Regex.IsMatch(lower, @"^[a-z]:$", RegexOptions.CultureInvariant)
                 || lower is @"c:\windows" or @"c:\windows\system32" or @"c:\users" or @"c:\program files" or @"c:\program files (x86)" or @"c:\programdata"
                 || lower.Contains(@"\temp", StringComparison.Ordinal) || lower.Contains("%temp%", StringComparison.Ordinal)
                 || lower.EndsWith(@"\downloads", StringComparison.Ordinal) || lower.EndsWith(@"\appdata", StringComparison.Ordinal)
                 || lower.EndsWith(@"\appdata\roaming", StringComparison.Ordinal) || lower.EndsWith(@"\appdata\local", StringComparison.Ordinal)
                 || Regex.IsMatch(lower, @"^c:\\users\\[^\\]+$", RegexOptions.CultureInvariant),
        };
        string why = risky
            ? "استثناء واسع كتير: بيخفي عن Defender أشياء أكتر بكتير من أداة وحدة، والبرامج الضارة بتضيف هيك استثناءات لتتخبّى. إذا مو إنت ضفته، شيله من «أمان ويندوز»."
            : "استثناء محدود. إذا إنت ضفته لأداة محل، عادي.";
        return new ExclusionCheck(v, kind, risky, why);
    }

    // ---------- remote-control programs ----------

    private static readonly (Regex Match, string Product)[] RemoteProducts =
    [
        (new(@"^chromoting$|chrome remote desktop", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "Chrome Remote Desktop"),
        (new(@"anydesk", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "AnyDesk"),
        (new(@"teamviewer", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "TeamViewer"),
        (new(@"rustdesk", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "RustDesk"),
        (new(@"ultraviewer|ultraview", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "UltraViewer"),
        (new(@"screenconnect|connectwise control", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "ScreenConnect"),
        (new(@"splashtop", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "Splashtop"),
        (new(@"logmein", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "LogMeIn"),
        (new(@"^rserver3$|radmin", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "Radmin"),
        (new(@"ammyy", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "Ammyy Admin"),
        (new(@"tvnserver|tightvnc|uvnc|ultravnc|vncserver|realvnc|tigervnc", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "VNC"),
        (new(@"parsec", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "Parsec"),
        (new(@"meshagent|mesh agent", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "MeshCentral"),
        (new(@"dwagent|dwservice", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "DWService"),
        (new(@"supremo", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "Supremo"),
        (new(@"zoho assist|zohoassist|zaservice", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "Zoho Assist"),
        (new(@"atera", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "Atera"),
        (new(@"ninjarmm", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "NinjaRMM"),
        (new(@"gotoassist|goto opener|gotoresolve", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "GoTo"),
    ];

    /// <summary>The remote-control product a Windows service belongs to, by its name or display name; null for anything else.</summary>
    public static string? RemoteProduct(string? serviceName, string? displayName)
    {
        foreach (var (match, product) in RemoteProducts)
            if (match.IsMatch(serviceName ?? string.Empty) || match.IsMatch(displayName ?? string.Empty)) return product;
        return null;
    }
}
