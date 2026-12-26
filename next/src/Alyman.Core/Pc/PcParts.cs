using System.Text.RegularExpressions;
using Alyman.Core.Devices;
using Alyman.Core.Drivers;

namespace Alyman.Core.Pc;

/// <summary>One part of the PC as Windows sees it now, with the driver it has.</summary>
/// <param name="Ids">Hardware IDs then compatible IDs: the order in which Windows prefers a driver for it.</param>
/// <param name="Code">Device Manager's problem code; 0 = working.</param>
/// <param name="Inf">The installed driver's published name ("oem12.inf", "hdaudio.inf"); empty when it has none.</param>
/// <param name="MatchedId">The ID the installed driver was chosen by.</param>
public sealed record PcPart(string InstanceId, string Name, string Class, string ClassGuid, IReadOnlyList<string> Ids, int Code,
    string Inf, string Provider, string Version, DateTime? Date, string MatchedId);

/// <summary>Why a part is looked up in the drivers library.</summary>
public enum PartNeed
{
    /// <summary>It is not: a phone (it has its own path), a part Windows' own driver is right for, a virtual device…</summary>
    None,
    /// <summary>It has no driver, or one that does not work.</summary>
    Missing,
    /// <summary>It runs on Windows' general driver, and its maker's own does more (graphics, sound, network…).</summary>
    Generic,
    /// <summary>It has its maker's driver: is there a newer one?</summary>
    Newer,
}

public enum PartVerdict
{
    /// <summary>The driver is not for this very part (often: only for another brand's computers).</summary>
    NotForIt,
    /// <summary>Windows would keep the installed one: that one names this part more exactly.</summary>
    WindowsKeepsOld,
    NotNewer,
    Offer,
}

/// <summary>
/// Drivers for any PC, brand or board: which parts are worth a look in Microsoft's drivers library, what to search for,
/// and whether a driver found there is really this part's and really better. The rules are the ones Windows itself
/// chooses a driver by (the most exact ID first, then the date, then the version), so what is offered is what it takes.
/// </summary>
public static partial class PcParts
{
    /// <summary>Virtual devices (ROOT, SWD), disks and screens have no driver to look for. ACP is the sound part inside AMD's processors (the microphones of a Ryzen laptop).</summary>
    private static readonly HashSet<string> Buses = new(StringComparer.OrdinalIgnoreCase) { "PCI", "USB", "HDAUDIO", "INTELAUDIO", "ACP", "ACPI", "HID" };

    /// <summary>Kinds whose maker's driver does more than Windows' general one.</summary>
    private static readonly HashSet<string> BetterFromMaker = new(StringComparer.OrdinalIgnoreCase) { "Display", "Net", "MEDIA", "Bluetooth", "Biometric" };

    private static readonly HashSet<string> Updatable = new(StringComparer.OrdinalIgnoreCase)
    {
        "Display", "Net", "MEDIA", "Bluetooth", "Biometric", "System", "USB", "HDC", "SCSIAdapter", "HIDClass", "Mouse", "Keyboard",
        "Camera", "Image", "Sensor", "Ports", "MTD", "SDHost", "Infrared",
    };

    /// <summary>Problem codes a driver can solve. Not 43 of a USB device (the cable or the device itself), not 22 (switched off on purpose).</summary>
    private static bool DriverProblem(PcPart p) =>
        p.Code is 1 or 10 or 18 or 28 or 31 or 32 or 37 or 39 or 48 or 52 || p.Code == 43 && !Bus(p).Equals("USB", StringComparison.OrdinalIgnoreCase);

    private static string Bus(PcPart p) => p.InstanceId.IndexOf('\\', StringComparison.Ordinal) is > 0 and var i ? p.InstanceId[..i] : string.Empty;

    [GeneratedRegex(@"^(?:PCI|HDAUDIO|INTELAUDIO|ACP)\\.*\bVEN_[0-9A-F]{4}&DEV_[0-9A-F]{4}|^(?:USB|HID)\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}|^ACPI\\(?!PNP|VEN_PNP)[A-Z0-9_&]{6,}$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex OwnId();

    [GeneratedRegex(@"&REV_[0-9A-F]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Rev();

    [GeneratedRegex(@"&SUBSYS_[0-9A-F]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Subsys();

    /// <summary>The long spelling Windows gives a board device first: ACPI\VEN_INT&amp;DEV_33D5 for ACPI\INT33D5.</summary>
    [GeneratedRegex(@"^ACPI\\VEN_([0-9A-Z]{3,4})&DEV_([0-9A-F]{4})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LongAcpi();

    [GeneratedRegex(@"&CC_[0-9A-F]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ClassCode();

    /// <summary>The part's IDs that name this very device: a driver chosen by one of the others would be one for a whole kind of device.</summary>
    public static IEnumerable<string> OwnIds(PcPart p)
    {
        ArgumentNullException.ThrowIfNull(p);
        return p.Ids.Select(i => i.Trim()).Where(i => OwnId().IsMatch(i));
    }

    /// <summary>Microsoft's own driver, the one that comes with Windows.</summary>
    public static bool IsWindowsOwn(string provider, string inf) =>
        provider.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) || inf.Length > 0 && !inf.StartsWith("oem", StringComparison.OrdinalIgnoreCase);

    public static PartNeed Need(PcPart p)
    {
        ArgumentNullException.ThrowIfNull(p);
        string bus = Bus(p);
        if (!Buses.Contains(bus) || p.Code is 22 or 45 || !p.Ids.Any(i => OwnId().IsMatch(i))) return PartNeed.None;
        if (PhoneModes.Identify(p.InstanceId, p.Ids) is not null) return PartNeed.None;
        if (DriverProblem(p)) return PartNeed.Missing;
        if (p.Code != 0 || p.Inf.Length == 0) return PartNeed.None;
        if (!IsWindowsOwn(p.Provider, p.Inf)) return Updatable.Contains(p.Class) ? PartNeed.Newer : PartNeed.None;
        // a USB headset or sound card is made for Windows' own USB sound driver; the rest of the USB kinds have a maker's one
        if (bus.Equals("HID", StringComparison.OrdinalIgnoreCase) || bus.Equals("USB", StringComparison.OrdinalIgnoreCase) && p.Class.Equals("MEDIA", StringComparison.OrdinalIgnoreCase))
            return PartNeed.None;
        return BetterFromMaker.Contains(p.Class) ? PartNeed.Generic : PartNeed.None;
    }

    /// <summary>What to search the library for, the most exact first: this very board's part, the same without its revision, the chip itself.</summary>
    public static IReadOnlyList<string> Queries(PcPart p)
    {
        ArgumentNullException.ThrowIfNull(p);
        var q = new List<string>();
        void Add(string s) { if (!q.Contains(s, StringComparer.Ordinal)) q.Add(s); }
        var own = p.Ids.Where(i => OwnId().IsMatch(i)).Select(i => i.Trim().ToUpperInvariant()).ToList();
        if (own.Count == 0) return q;
        // drivers name a board device by its short ID, and the library finds nothing for the long one
        if (LongAcpi().Match(own[0]) is { Success: true } acpi) Add(@"ACPI\" + acpi.Groups[1].Value + acpi.Groups[2].Value);
        // and AMD's sound part by its revision, not by the board it is on
        if (own.FirstOrDefault(i => i.StartsWith(@"ACP\", StringComparison.Ordinal) && Rev().IsMatch(i) && !Subsys().IsMatch(i)) is { } sound) Add(sound);
        Add(own[0]);
        Add(Rev().Replace(own[0], string.Empty));
        Add(ClassCode().Replace(Subsys().Replace(Rev().Replace(own[0], string.Empty), string.Empty), string.Empty));
        return q;
    }

    private static int IndexOf(IReadOnlyList<string> ids, Func<string, bool> hit)
    {
        for (int i = 0; i < ids.Count; i++) if (hit(ids[i].Trim())) return i;
        return -1;
    }

    /// <summary>The part's own ID the driver is chosen by; null when it is not for this part. IDs a whole kind of device shares do not count.</summary>
    public static string? MatchOf(PcPart p, CatalogDetail d)
    {
        ArgumentNullException.ThrowIfNull(p);
        ArgumentNullException.ThrowIfNull(d);
        var theirs = d.HardwareIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        int i = IndexOf(p.Ids, x => OwnId().IsMatch(x) && theirs.Contains(x));
        return i < 0 ? null : p.Ids[i].Trim();
    }

    public static PartVerdict Judge(PcPart p, CatalogDetail d)
    {
        if (MatchOf(p, d) is not { } match) return PartVerdict.NotForIt;
        var need = Need(p);
        if (need == PartNeed.None) return PartVerdict.NotForIt;
        bool same = p.Version.Length > 0 && p.Version == d.Version;
        if (need == PartNeed.Missing) return same ? PartVerdict.NotNewer : PartVerdict.Offer;      // the one that fails now is no answer
        int offered = IndexOf(p.Ids, x => x.Equals(match, StringComparison.OrdinalIgnoreCase)), now = IndexOf(p.Ids, x => x.Equals(p.MatchedId, StringComparison.OrdinalIgnoreCase));
        if (now >= 0 && offered > now) return PartVerdict.WindowsKeepsOld;
        if (same) return PartVerdict.NotNewer;
        return PcDrivers.Newer(d.Version, d.Date, p.Version, p.Date) ? PartVerdict.Offer : PartVerdict.NotNewer;
    }

    [GeneratedRegex(@"^\s*ClassGUID\s*=\s*""?(\{[0-9A-F-]{36}\})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex ClassLine();

    /// <summary>The setup class of INF files that only add to another driver.</summary>
    public const string ExtensionClass = "{e2f84ce7-8efa-411c-aa69-97454ca4cb57}";

    /// <summary>The kind of device an INF is for (lower case, with braces); empty when it does not say.</summary>
    public static string InfClass(string infText)
    {
        ArgumentNullException.ThrowIfNull(infText);
        return ClassLine().Match(infText) is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : string.Empty;
    }

    /// <summary>
    /// Whether an INF of a downloaded package may be given to Windows for this part: one of the same kind, or any kind
    /// for a part that has no driver yet. A sound driver is never put on a network card, whatever the package says.
    /// </summary>
    public static bool SameKind(PcPart p, string infClass)
    {
        ArgumentNullException.ThrowIfNull(p);
        return infClass != ExtensionClass && (p.ClassGuid.Length == 0 || infClass.Length == 0 || p.ClassGuid.Equals(infClass, StringComparison.OrdinalIgnoreCase));
    }
}
