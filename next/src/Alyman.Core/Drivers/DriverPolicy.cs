using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Alyman.Core.Devices;

namespace Alyman.Core.Drivers;

/// <summary>Where a Windows stands with Microsoft's driver policy of 2026.</summary>
public enum PolicyMode
{
    /// <summary>A Windows the policy does not come to (Windows 10, Windows 11 before 24H2).</summary>
    NotHere,
    /// <summary>A Windows it comes to, but the update that brings it is not in yet, or it was switched off.</summary>
    NotYet,
    /// <summary>Windows only writes down what it would stop.</summary>
    Evaluation,
    /// <summary>Windows stops them.</summary>
    Enforced,
}

/// <summary>What becomes of a driver, from best to worst.</summary>
public enum DriverFate
{
    /// <summary>Brings no kernel code of its own: Windows' own drivers do the work.</summary>
    Windows,
    /// <summary>Signed by Microsoft: stays.</summary>
    Microsoft,
    /// <summary>Old, but on Microsoft's list of accepted ones: stays.</summary>
    Listed,
    /// <summary>Its file could not be read.</summary>
    Unread,
    /// <summary>No signature at all: Windows did not load it before the policy either.</summary>
    NotSigned,
    /// <summary>Old and not on the list: stops when the policy is enforced.</summary>
    WillStop,
    /// <summary>Windows has already stopped it.</summary>
    Stopped,
}

/// <summary>One driver on this PC, judged.</summary>
/// <param name="Published">Its package in the driver store (oemNN.inf); for a driver a program put in by itself, the service's name.</param>
/// <param name="Phone">Serves phones (COM port, ADB, USB…), not another part of the PC.</param>
/// <param name="Ids">The devices it names.</param>
/// <param name="Hashes">Fingerprints of its kernel files.</param>
public sealed record PolicyDriver(string Published, string Provider, string Version, string ClassName, bool Phone, IReadOnlyList<string> Files,
    string Signer, DriverFate Fate, IReadOnlyList<string> Ids, IReadOnlyList<string> Hashes)
{
    /// <summary>Windows itself wrote down that this one breaks the policy.</summary>
    public bool Recorded { get; init; }
    /// <summary>Came with a program, without a package in the driver store.</summary>
    public bool Loose { get; init; }
    /// <summary>The package in the store that takes over, "oem44.inf (UNISOC 4.20.48.1)"; empty when none names its devices.</summary>
    public string Replacement { get; init; } = string.Empty;
    /// <summary>How many of its devices such packages name, and which ones none does.</summary>
    public int Covered { get; init; }
    public IReadOnlyList<string> Missing { get; init; } = [];

    public bool Risk => Fate is DriverFate.WillStop or DriverFate.Stopped;
    /// <summary>A phone driver that stops, while some of its phone modes have no other driver: worth looking for one.</summary>
    public bool Open => Risk && Phone && Missing.Count > 0;
    public string Name => Provider.Length > 0 ? Provider : Files.Count > 0 ? Files[0] : Published;
    /// <summary>The same driver again, even after Windows gave its package another number.</summary>
    public string Key => Hashes.Where(h => h.Length == 64).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } files ? string.Join('+', files) : (Provider + "|" + Version + "|" + string.Join(',', Files)).ToUpperInvariant();
}

/// <summary>One line Windows wrote about a driver that breaks the policy.</summary>
/// <param name="Hash">The file's SHA-256 (Authenticode), as in <see cref="SignedImage.Sha256"/>.</param>
/// <param name="Stopped">It was stopped (3077), not only written down (3076).</param>
public sealed record PolicyEvent(DateTime At, string File, string Hash, string Product, bool Stopped);

/// <summary>A driver Windows wrote about, kept because Windows' own log rolls over.</summary>
public sealed record PolicySeen(string File, string Hash, string Product, DateTime First, DateTime Last, bool Stopped);

/// <summary>What the program remembers about the policy on this PC (Drivers\driver-policy.json).</summary>
/// <param name="Mode">How it stood at the last look, and since when (UTC) the program has seen it so.</param>
/// <param name="Told">What the technician was already told, so nothing is said twice.</param>
public sealed record PolicyMemory(string Mode, DateTime Since, IReadOnlyList<PolicySeen> Seen, IReadOnlyList<string> Told, DateTime? Reminded)
{
    public static PolicyMemory Empty { get; } = new(string.Empty, default, [], [], null);
    /// <summary>Which installation of Windows this is about: the file goes along with the shop's data to a new one, where it says nothing.</summary>
    public string Windows { get; init; } = string.Empty;
}

/// <summary>Something to tell the technician, and the memory once it was told.</summary>
public sealed record PolicyAlarm(string Title, string Text, PolicyMemory After);

/// <summary>
/// Microsoft's driver policy of 2026 (Windows 11 24H2 and later): the kernel stops accepting drivers that are not signed
/// by Microsoft, but for a list of known older ones. First Windows evaluates (it writes down what it would stop), and
/// after at least 30 days, 250 hours of use and 3 restarts without such a driver it enforces. Many drivers of flashing
/// tools are of that old kind. All the rules are here; nothing in the program ever touches the policy itself.
/// </summary>
public static partial class DriverPolicy
{
    public const string FileName = "driver-policy.json";
    public const string LogName = "Microsoft-Windows-CodeIntegrity/Operational";
    public const string AuditId = "784c4414-79f4-4c32-a6a5-f0fb42a51d0d";
    public const string EnforceId = "8f9cb695-5d48-48d6-a329-7202b44607e3";
    /// <summary>Microsoft's own page about it.</summary>
    public const string Page = "https://support.microsoft.com/en-us/windows/hardware/drivers/the-windows-driver-policy";
    /// <summary>Windows 11 24H2: the first build it comes to.</summary>
    public const int FirstBuild = 26100;
    private const int DaysAtLeast = 30, HoursAtLeast = 250, RemindFromDay = 20, PassingDays = 60, MaxSeen = 200, MaxTold = 500;

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    // ---------- what Windows says ----------

    /// <summary>The policies that are at work now, from CiTool.exe -lp -json; null when it is not that.</summary>
    public static IReadOnlyList<string>? ActivePolicies(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("Policies", out var list) || list.ValueKind != JsonValueKind.Array) return null;
            var active = new List<string>();
            foreach (var p in list.EnumerateArray())
                if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("PolicyID", out var id) && id.ValueKind == JsonValueKind.String
                    && p.TryGetProperty("IsEnforced", out var on) && on.ValueKind == JsonValueKind.True)
                    active.Add(id.GetString()!.Trim('{', '}').ToLowerInvariant());
            return active;
        }
        catch (JsonException) { return null; }
    }

    /// <param name="active">Ids of the policies at work.</param>
    public static PolicyMode Mode(int build, IEnumerable<string> active)
    {
        ArgumentNullException.ThrowIfNull(active);
        var ids = active.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return ids.Contains(EnforceId) ? PolicyMode.Enforced : ids.Contains(AuditId) ? PolicyMode.Evaluation : build >= FirstBuild ? PolicyMode.NotYet : PolicyMode.NotHere;
    }

    /// <summary>One event of Windows' code integrity log, as XML; null when it is about something else than this policy.</summary>
    public static PolicyEvent? Event(string xml)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var root = XElement.Load(reader);
            XNamespace ns = root.Name.Namespace;
            var system = root.Element(ns + "System");
            string id = system?.Element(ns + "EventID")?.Value.Trim() ?? string.Empty;
            if (id is not ("3076" or "3077")) return null;
            var data = root.Element(ns + "EventData")?.Elements(ns + "Data").ToList() ?? [];
            string Of(string name) => data.Find(d => (string?)d.Attribute("Name") == name)?.Value.Trim() ?? string.Empty;
            string policy = Of("PolicyGUID").Trim('{', '}');
            if (!policy.Equals(AuditId, StringComparison.OrdinalIgnoreCase) && !policy.Equals(EnforceId, StringComparison.OrdinalIgnoreCase)) return null;
            if (!DateTime.TryParse((string?)system!.Element(ns + "TimeCreated")?.Attribute("SystemTime"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at)) return null;
            string product = Of("ProductName");
            return new PolicyEvent(at, Leaf(Of("File Name")), Of("SHA256 Hash").ToUpperInvariant(), product.Length > 0 ? product : Of("FileDescription"), id == "3077");
        }
        catch (Exception e) when (e is XmlException or InvalidOperationException) { return null; }
    }

    // ---------- judging a driver ----------

    /// <summary>Kernel files that ship with Windows: a package that only uses these brings no kernel code of its own.</summary>
    private static readonly HashSet<string> WindowsFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "winusb.sys", "usbser.sys", "wudfrd.sys", "usbccgp.sys", "rndismp.sys", "rndismp6.sys", "wpdupfltr.sys", "umbus.sys", "hidusb.sys", "usbstor.sys",
    };

    public static bool IsWindowsFile(string leaf) => WindowsFiles.Contains(leaf);

    /// <summary>A file name from an INF line or a path, such as "%12%\qcusbser.sys".</summary>
    public static string Leaf(string path) => (path ?? string.Empty).Replace('/', '\\').Split('\\').LastOrDefault()?.Trim().Trim('"') ?? string.Empty;

    /// <summary>The CN of a certificate subject ("MediaTek Inc."), for showing.</summary>
    public static string CommonName(string? subject)
    {
        if (string.IsNullOrWhiteSpace(subject)) return string.Empty;
        var m = CommonNameIn().Match(subject);
        return (m.Success ? m.Groups["quoted"].Success ? m.Groups["quoted"].Value.Replace("\"\"", "\"", StringComparison.Ordinal) : m.Groups["plain"].Value : subject).Trim();
    }

    [GeneratedRegex("""(?:^|,)\s*CN=(?:"(?<quoted>(?:[^"]|"")*)"|(?<plain>[^,]*))""", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex CommonNameIn();

    /// <summary>Signed by Microsoft: for a maker (its hardware program) or as Microsoft's own file.</summary>
    public static bool IsMicrosofts(string? subject) => DriverCatalog.IsMicrosoftSigner(subject) || subject is not null && Organization().IsMatch(QuotedText().Replace(subject, "x"));

    [GeneratedRegex(@"(?:^|,)\s*O=Microsoft Corporation\s*(?:,|$)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Organization();
    [GeneratedRegex("\"(?:[^\"]|\"\")*\"", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedText();

    /// <summary>The file of a driver service, from its ImagePath; null for one that is on no drive of this PC.</summary>
    /// <param name="name">The service: where its entry names no file, Windows takes drivers\name.sys.</param>
    public static string? ServicePath(string imagePath, string windowsDir, string name)
    {
        ArgumentNullException.ThrowIfNull(imagePath);
        string w = windowsDir.TrimEnd('\\'), p = imagePath.Trim().Trim('"').Replace('/', '\\');
        if (p.Length == 0) return w + @"\System32\drivers\" + name + ".sys";
        foreach (var root in new[] { @"\SystemRoot\", @"%SystemRoot%\", @"%windir%\" })
            if (p.StartsWith(root, StringComparison.OrdinalIgnoreCase)) p = w + "\\" + p[root.Length..];
        if (p.StartsWith(@"\??\", StringComparison.Ordinal)) p = p[4..];
        if (p.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase)) p = w + "\\" + p;
        return p.Length > 3 && char.IsAsciiLetter(p[0]) && p[1] == ':' && p[2] == '\\' ? p : null;
    }

    /// <summary>One kernel file of a driver.</summary>
    /// <param name="catalog">The signature of the package it came in; null when there is none that is valid.</param>
    /// <param name="image">The file; null when it could not be found or read.</param>
    public static DriverFate Judge(CodeSignature? catalog, SignedImage? image, DriverAllowList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        var signatures = (image?.Signatures ?? []).Concat(catalog is null ? [] : [catalog]).ToList();
        if (signatures.Any(s => IsMicrosofts(s.Signer))) return DriverFate.Microsoft;
        if (list.Accepts(signatures.SelectMany(s => s.Chain).ToList(), image?.Hashes ?? []) != ListAnswer.No) return DriverFate.Listed;
        if (image is null) return DriverFate.Unread;
        return signatures.Count == 0 ? DriverFate.NotSigned : DriverFate.WillStop;
    }

    /// <summary>A package goes as far as the worst of its kernel files.</summary>
    public static DriverFate Worst(IEnumerable<DriverFate> files) => files.DefaultIfEmpty(DriverFate.Windows).Max();

    [GeneratedRegex(@"^USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(?:&REV_[0-9A-F]{4})?(?<part>&MI_[0-9A-F]{2})?", RegexOptions.CultureInvariant)]
    private static partial Regex UsbId();

    /// <summary>"USB\VID_1782&amp;PID_4D00&amp;MI_01" out of a hardware ID, without the revision; empty for anything else.</summary>
    private static string Plain(string id)
    {
        var m = UsbId().Match((id ?? string.Empty).ToUpperInvariant());
        return m.Success ? m.Value[..21] + m.Groups["part"].Value : string.Empty;
    }

    /// <summary>
    /// For the drivers that stop: which package that stays names the same devices. Only the phone modes the program knows
    /// count, when the driver names any: an old package also lists a hundred devices nobody has.
    /// </summary>
    public static IReadOnlyList<PolicyDriver> WithReplacements(IReadOnlyList<PolicyDriver> drivers)
    {
        ArgumentNullException.ThrowIfNull(drivers);
        var stay = drivers.Where(d => d.Fate is DriverFate.Microsoft or DriverFate.Windows or DriverFate.Listed && !d.Loose)
            .Select(d => (Driver: d, Ids: d.Ids.Select(Plain).Where(i => i.Length > 0).ToHashSet(StringComparer.Ordinal))).Where(d => d.Ids.Count > 0).ToList();
        return drivers.Select(d =>
        {
            if (!d.Risk) return d;
            var ids = d.Ids.Select(Plain).Where(i => i.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            if (ids.Where(i => PhoneModes.Identify(i) is not null).ToList() is { Count: > 0 } known) ids = known;
            if (ids.Count == 0) return d;
            var missing = ids.Where(i => !stay.Any(s => s.Ids.Contains(i))).ToList();
            var best = stay.Select(s => (s.Driver, Count: ids.Count(s.Ids.Contains))).Where(s => s.Count > 0).OrderByDescending(s => s.Count).ThenByDescending(s => s.Driver.Fate == DriverFate.Microsoft).FirstOrDefault().Driver;
            return d with
            {
                Covered = ids.Count - missing.Count, Missing = missing,
                Replacement = best is null ? string.Empty : best.Published + " (" + (best.Provider + " " + best.Version).Trim() + ")",
            };
        }).ToList();
    }

    /// <summary>What Windows itself wrote down wins over the judgement from the list, unless Microsoft renewed the list after that.</summary>
    /// <param name="listAt">When the list that judged it came to this Windows (UTC); null for the one that came with the program.</param>
    public static PolicyDriver WithRecord(PolicyDriver driver, IReadOnlyList<PolicySeen> seen, DateTime? listAt)
    {
        ArgumentNullException.ThrowIfNull(driver);
        ArgumentNullException.ThrowIfNull(seen);
        var mine = seen.Where(s => driver.Hashes.Contains(s.Hash, StringComparer.OrdinalIgnoreCase) && !(driver.Fate == DriverFate.Listed && listAt > s.Last)).ToList();
        return mine.Count == 0 ? driver : driver with { Recorded = true, Fate = mine.Any(s => s.Stopped) ? DriverFate.Stopped : DriverFate.WillStop };
    }

    /// <summary>
    /// Adds the ones Windows wrote about that are on this PC in no form any more: many flashing tools put a driver in when
    /// they start and take it out when they end.
    /// </summary>
    public static IReadOnlyList<PolicyDriver> WithPassing(IReadOnlyList<PolicyDriver> drivers, IReadOnlyList<PolicySeen> seen, DriverAllowList list, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(drivers);
        ArgumentNullException.ThrowIfNull(seen);
        ArgumentNullException.ThrowIfNull(list);
        var known = drivers.SelectMany(d => d.Hashes).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var passing = seen.Where(s => s.Hash.Length > 0 && !known.Contains(s.Hash) && now - s.Last < TimeSpan.FromDays(PassingDays) && list.Accepts([], [s.Hash]) == ListAnswer.No)
            .Select(s => new PolicyDriver(string.Empty, s.Product, string.Empty, "برنامج", false, [s.File], string.Empty, s.Stopped ? DriverFate.Stopped : DriverFate.WillStop, [], [s.Hash]) { Loose = true, Recorded = true }).ToList();
        return passing.Count == 0 ? drivers : [.. drivers, .. passing];
    }

    // ---------- the memory ----------

    public static bool IsGood(string json)
    {
        try { return JsonSerializer.Deserialize<PolicyMemory>(json) is { Mode: not null, Seen: not null, Told: not null }; }
        catch (JsonException) { return false; }
    }

    public static PolicyMemory Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 1024 * 1024) return PolicyMemory.Empty;
        try
        {
            return JsonSerializer.Deserialize<PolicyMemory>(json) is { Mode: not null, Seen: not null, Told: not null, Windows: not null } m
                ? m with { Seen = m.Seen.Where(s => s is { File: not null, Hash: not null, Product: not null }).ToList(), Told = m.Told.Where(t => t is not null).ToList() }
                : PolicyMemory.Empty;
        }
        catch (JsonException) { return PolicyMemory.Empty; }
    }

    public static string Serialize(PolicyMemory memory) => JsonSerializer.Serialize(memory, Indented);
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>Takes in how the policy stands now and what Windows wrote since. Returns the same object when nothing is new.</summary>
    /// <param name="windows">This installation of Windows. On another one than the memory is about, it begins anew.</param>
    public static PolicyMemory Learn(PolicyMemory memory, PolicyMode mode, IEnumerable<PolicyEvent> events, DateTime now, string windows = "")
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(events);
        if (memory.Windows != windows) memory = PolicyMemory.Empty with { Windows = windows };
        var seen = memory.Seen.ToList();
        bool changed = false;
        foreach (var e in events.OrderBy(e => e.At))
        {
            int i = seen.FindIndex(s => e.Hash.Length > 0 ? s.Hash.Equals(e.Hash, StringComparison.OrdinalIgnoreCase) : s.Hash.Length == 0 && s.File.Equals(e.File, StringComparison.OrdinalIgnoreCase));
            if (i < 0) { seen.Add(new PolicySeen(e.File, e.Hash, e.Product, e.At, e.At, e.Stopped)); changed = true; }
            else if (e.At > seen[i].Last || e.Stopped && !seen[i].Stopped)
            {
                seen[i] = seen[i] with { Last = e.At > seen[i].Last ? e.At : seen[i].Last, Stopped = seen[i].Stopped || e.Stopped };
                changed = true;
            }
        }
        if (memory.Mode != mode.ToString()) { memory = memory with { Mode = mode.ToString(), Since = now }; changed = true; }
        return changed ? memory with { Seen = seen.OrderByDescending(s => s.Last).Take(MaxSeen).ToList() } : memory;
    }

    /// <summary>
    /// The first day Windows could begin to stop drivers: 30 days after the evaluation began, and 250 hours of use after
    /// the last old driver it saw. How many hours and restarts it has counted, Windows does not say anywhere.
    /// </summary>
    public static DateTime Earliest(DateTime began, IEnumerable<PolicySeen> seen)
    {
        ArgumentNullException.ThrowIfNull(seen);
        var day = began.AddDays(DaysAtLeast);
        var last = seen.Select(s => s.Last).DefaultIfEmpty(DateTime.MinValue).Max();
        return last == DateTime.MinValue || last.AddHours(HoursAtLeast) <= day ? day : last.AddHours(HoursAtLeast);
    }

    // ---------- when to tell the technician ----------

    private static string Names(IEnumerable<string> names)
    {
        var all = names.Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return string.Join("، ", all.Take(3).Select(n => "\u2066" + n + "\u2069")) + (all.Count > 3 ? " وغيرهن" : string.Empty);
    }

    private static PolicyMemory Tell(PolicyMemory m, IEnumerable<string> keys) => m with { Told = m.Told.Concat(keys).Distinct(StringComparer.Ordinal).TakeLast(MaxTold).ToList() };

    /// <summary>
    /// The most urgent thing the technician does not know yet, or null. One at a time: the next one comes at the next look.
    /// On a Windows the policy does not come to there is nothing to warn of; the page has the forecast.
    /// </summary>
    /// <param name="began">When Windows began to evaluate (UTC), if it says so.</param>
    public static PolicyAlarm? Alarm(PolicyMemory memory, PolicyMode mode, DateTime? began, IReadOnlyList<PolicyDriver> drivers, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(drivers);
        if (mode == PolicyMode.NotHere) return null;
        var told = memory.Told.ToHashSet(StringComparer.Ordinal);

        var stopped = memory.Seen.Where(s => s.Stopped && !told.Contains("stop|" + s.Hash + s.File)).ToList();
        if (stopped.Count > 0)
        {
            PolicyDriver? Of(PolicySeen s) => drivers.FirstOrDefault(d => d.Hashes.Contains(s.Hash, StringComparer.OrdinalIgnoreCase));
            var who = stopped.Select(s => Of(s)?.Name ?? (s.Product.Length > 0 ? s.Product : s.File));
            return new PolicyAlarm("ويندوز وقّف تعريف قديم", Names(who) + ": ما عاد يشتغل على هالويندوز بسبب سياسة التعاريف. الحل: «الكمبيوتر ← جاهزية التفليش ← جهّز البدائل الموقّعة»",
                Tell(memory, stopped.SelectMany(s => new[] { "stop|" + s.Hash + s.File, "risk|" + (Of(s)?.Key ?? s.Hash) })));
        }

        var risk = drivers.Where(d => d.Fate == DriverFate.WillStop).ToList();
        string phase = "on|" + memory.Since.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (mode == PolicyMode.Enforced && risk.Count > 0 && !told.Contains(phase))
            return new PolicyAlarm("سياسة التعاريف تفعّلت بويندوز", Count(risk.Count) + " ما رح يشتغل من هلّق: " + Names(risk.Select(d => d.Name)) + ". جهّز بدائلهن الموقّعة من «الكمبيوتر ← جاهزية التفليش»",
                Tell(memory, risk.Select(d => "risk|" + d.Key).Append(phase)));

        var fresh = risk.Where(d => !told.Contains("risk|" + d.Key)).ToList();
        if (fresh.Count > 0)
        {
            int without = fresh.Count(d => d.Replacement.Length == 0 || d.Missing.Count > 0);
            return new PolicyAlarm(mode == PolicyMode.Enforced ? "تعريف ما بيشتغل على هالويندوز" : "تعريف رح يوقّفه ويندوز",
                Names(fresh.Select(d => d.Name)) + ": " + (mode == PolicyMode.Enforced ? "موقّع بالطريقة القديمة ومش على لائحة مايكروسوفت" : "لسا شغّال، بس بيوقف لما تتفعّل سياسة التعاريف") + ". "
                + (without == 0 ? "بديله الموقّع جاهز بويندوز" : "التفاصيل والبدائل: «الكمبيوتر ← جاهزية التفليش»"),
                Tell(memory, fresh.Select(d => "risk|" + d.Key)));
        }

        // near the end of the evaluation, once a week, and only while something is really missing
        var open = risk.Where(d => d.Phone && (d.Replacement.Length == 0 || d.Missing.Count > 0)).ToList();
        if (mode == PolicyMode.Evaluation && open.Count > 0 && now >= (began ?? memory.Since).AddDays(RemindFromDay) && (memory.Reminded is not { } last || now >= last.AddDays(7)))
            return new PolicyAlarm("تذكير: تعاريف رح يوقّفها ويندوز", Count(open.Count) + " لسا بلا بديل كامل: " + Names(open.Select(d => d.Name)) + ". ويندوز ممكن يفعّل السياسة من " + Day(Earliest(began ?? memory.Since, memory.Seen)) + " وطالع",
                memory with { Reminded = now });
        return null;
    }

    /// <summary>For the first page: one line while something has to be done now or soon, otherwise empty.</summary>
    public static string Notice(PolicyMode mode, DateTime? began, PolicyMemory memory, IReadOnlyList<PolicyDriver> drivers, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(drivers);
        var open = Open(drivers);
        if (mode is PolicyMode.NotHere or PolicyMode.NotYet || open.Count == 0) return string.Empty;
        if (mode == PolicyMode.Enforced) return "ويندوز وقّف " + Count(open.Count) + " من النوع القديم: " + Names(open.Select(d => d.Name));
        return open.Any(d => d.Phone) && now >= (began ?? memory.Since).AddDays(RemindFromDay)
            ? Count(open.Count) + " رح يوقّفهن ويندوز لما تتفعّل سياسة التعاريف: " + Names(open.Select(d => d.Name)) : string.Empty;
    }

    private static List<PolicyDriver> Open(IReadOnlyList<PolicyDriver> drivers) => drivers.Where(d => d.Risk && (d.Replacement.Length == 0 || d.Missing.Count > 0)).ToList();

    /// <summary>What the line of <see cref="Notice"/> is about. Put off by the technician, it comes back for something new, not because one of them was solved.</summary>
    public static IReadOnlyList<string> NoticeAbout(PolicyMode mode, IReadOnlyList<PolicyDriver> drivers)
    {
        ArgumentNullException.ThrowIfNull(drivers);
        return Open(drivers).Select(d => (mode == PolicyMode.Enforced ? "stopped " : "coming ") + d.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>For Claude: which drivers the policy stops or will stop, in one line; empty when none.</summary>
    public static string Fact(PolicyMode mode, IReadOnlyList<PolicyDriver> drivers)
    {
        ArgumentNullException.ThrowIfNull(drivers);
        var risk = drivers.Where(d => d.Risk).ToList();
        if (risk.Count == 0) return string.Empty;
        string how = mode switch
        {
            PolicyMode.NotHere => "بتوقف بس إذا انتقل الكمبيوتر لويندوز 11",
            PolicyMode.Enforced => "ما بتشتغل: السياسة مفعّلة",
            PolicyMode.Evaluation => "رح تتوقف لما يخلص تقييم ويندوز",
            _ => "رح تتوقف لما توصل السياسة",
        };
        return how + ": " + string.Join("، ", risk.Take(6).Select(d => d.Name + " (" + string.Join(", ", d.Files.Take(2)) + ")" + (d.Replacement.Length > 0 && d.Missing.Count == 0 ? " بديله جاهز" : string.Empty))) + (risk.Count > 6 ? "، وكمان " + N(risk.Count - 6) : string.Empty);
    }

    private static string Count(int n) => n switch { 1 => "تعريف واحد", 2 => "تعريفين", <= 10 => N(n) + " تعاريف", _ => N(n) + " تعريف" };
    private static string Day(DateTime utc) => utc.ToLocalTime().ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);

    // ---------- words for the page ----------

    public static (string Title, string Words) Say(PolicyMode mode, DateTime? began, PolicyMemory memory, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(memory);
        switch (mode)
        {
            case PolicyMode.NotHere:
                return ("ما بتنطبق على هالويندوز", "السياسة بتوصل بس لويندوز 11 (24H2 وأحدث). هون كل التعاريف بتضل تشتغل، والنتيجة تحت توقّع: شو بيصير فيهن إذا نقلت لويندوز 11");
            case PolicyMode.NotYet:
                return ("ما وصلت لهلّق", "هالويندوز من النسخ يلي بتوصلها السياسة مع تحديثات مايكروسوفت، بس لسا مش شغّالة عليه");
            case PolicyMode.Enforced:
                return ("مفعّلة: ويندوز عم يوقّف التعاريف القديمة", "أي تعريف قديم مش على لائحة مايكروسوفت ما عاد يشتغل. الحل الصح تعريف أحدث موقّع من مايكروسوفت، مش إطفاء الحماية");
            default:
                var since = began ?? memory.Since;
                var from = Earliest(since, memory.Seen);
                string start = (began is null ? "البرنامج شافها أول مرة " : "بلّشت ") + Day(since) + ". ";
                return ("وضع التقييم: ويندوز عم يراقب وما عم يوقّف", start + "بتتفعّل بعد 30 يوم على الأقل و250 ساعة شغل و3 إقلاعات بلا ولا تعريف مخالف، يعني "
                    + (from > now ? "مو قبل " + Day(from) : "بأي وقت من هلّق") + ". وكل ما اشتغل تعريف مخالف بيرجع عدّاد الساعات والإقلاعات من الصفر");
        }
    }

    public static string Word(DriverFate fate, PolicyMode mode) => fate switch
    {
        DriverFate.Windows => "بيستعمل تعريف ويندوز",
        DriverFate.Microsoft => "موقّع من مايكروسوفت",
        DriverFate.Listed => "قديم، وعلى لائحة السماح",
        DriverFate.Unread => "ما انقرأ ملفه",
        DriverFate.NotSigned => "غير موقّع",
        DriverFate.Stopped => "وقّفه ويندوز",
        _ => mode == PolicyMode.Enforced ? "ما بيشتغل" : mode == PolicyMode.NotHere ? "بيوقف على ويندوز 11" : "رح يوقف",
    };
}
