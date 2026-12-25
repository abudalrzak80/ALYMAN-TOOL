using System.Text.RegularExpressions;

namespace Alyman.Core.Drivers;

/// <summary>Which trusted Windows driver a bare interface gets bound to.</summary>
public enum BindKind { None, Mtp, Adb, Fastboot, Serial }

/// <summary>What to do with one UpperFilters/LowerFilters value.</summary>
public sealed record FilterPlan(IReadOnlyList<string> Keep, IReadOnlyList<string> Drop)
{
    public bool Changes => Drop.Count > 0;
}

/// <summary>
/// The MTP root-cause rules (ported from v10 "SAMSUNG / MTP ROOT FIX"). The yellow mark on MTP keeps coming
/// back when only the symptom is fixed. The usual causes on a flashing bench, in order:
/// 1) a filter on the WPD device class (Windows puts none there) or a filter whose driver service is gone → Code 19;
/// 2) a third-party driver package for the WPD class that Windows prefers over its own and then fails → event 25088;
/// 3) a startup program that adds the filter back after each restart.
/// </summary>
public static partial class Mtp
{
    public const string WpdClassGuid = "{EEC5AD98-8080-425F-922A-DABF3DE3F69A}";
    public const string UsbClassGuid = "{36FC9E60-C465-11CF-8056-444553540000}";

    /// <summary>Phone makers whose USB device keys are checked for dangling filters.</summary>
    public static IReadOnlySet<string> PhoneVids { get; } = new HashSet<string>(
        // every maker of the phone table but Apple (05AC is also its keyboards and mice), and one old MTP number
        Devices.PhoneModes.KnownVids.Where(v => v != 0x05AC).Select(v => v.ToString("X4", System.Globalization.CultureInfo.InvariantCulture)).Append("0A9D"),
        StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"^VID_([0-9A-F]{4})&", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VidKey();

    /// <summary>A key name under Enum\USB (e.g. VID_04E8&amp;PID_6860) that belongs to a phone.</summary>
    public static bool IsPhoneUsbKey(string keyName)
    {
        ArgumentNullException.ThrowIfNull(keyName);
        var m = VidKey().Match(keyName);
        return m.Success && PhoneVids.Contains(m.Groups[1].Value);
    }

    /// <summary>
    /// On the WPD class every filter is foreign and goes. Anywhere else only a filter whose driver service no
    /// longer exists goes: it is the one that stops the device with Code 19; a working filter is left alone.
    /// </summary>
    public static FilterPlan PlanFilters(IEnumerable<string> values, bool wpdClass, Func<string, bool> serviceExists)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(serviceExists);
        var names = values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).ToList();
        if (wpdClass) return new FilterPlan([], names);
        return new FilterPlan(names.Where(serviceExists).ToList(), names.Where(n => !serviceExists(n)).ToList());
    }

    /// <summary>Third-party packages registered for the WPD (portable devices) class.</summary>
    public static IReadOnlyList<DriverPackage> ForeignWpdPackages(IEnumerable<DriverPackage> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        return packages.Where(p => p.ClassName.Equals("WPD", StringComparison.OrdinalIgnoreCase)
                                || p.ClassName.Contains(WpdClassGuid.Trim('{', '}'), StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>
    /// Samsung's own MTP package is the one known to break MTP; removing it leaves the modem and Odin drivers
    /// in place and Windows falls back to its own MTP driver. Other makers' packages are only reported.
    /// </summary>
    public static bool SafeToRemove(DriverPackage p)
    {
        ArgumentNullException.ThrowIfNull(p);
        return p.Provider.Contains("samsung", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"(^|[^a-z])(mtp|wpd)([^a-z]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MtpWord();

    /// <summary>A startup (Run) entry that mentions MTP or WPD: the usual suspect when the filter comes back.</summary>
    public static bool IsSuspectStartup(string name, string command)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(command);
        return MtpWord().IsMatch(name + " " + command) && !command.Contains("minitool", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A device that should show as MTP but does not work. ADB interfaces are not MTP.</summary>
    public static bool IsBrokenMtp(string pnpClass, string name, string instanceId, int errorCode) =>
        errorCode is not (0 or 45)
        && !string.Equals(pnpClass, "AndroidUsbDeviceClass", StringComparison.OrdinalIgnoreCase)
        && (string.Equals(pnpClass, "WPD", StringComparison.OrdinalIgnoreCase)
            || name.Contains("MTP", StringComparison.OrdinalIgnoreCase)
            || instanceId.Contains("MS_COMP_MTP", StringComparison.OrdinalIgnoreCase));

    /// <summary>Samsung or MTP entries worth listing in the diagnosis.</summary>
    public static bool IsMtpRelated(string pnpClass, string instanceId) =>
        string.Equals(pnpClass, "WPD", StringComparison.OrdinalIgnoreCase)
        || instanceId.Contains("VID_04E8", StringComparison.OrdinalIgnoreCase)
        || instanceId.Contains("MS_COMP_MTP", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"SubClass_42&Prot_03", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FastbootId();

    [GeneratedRegex(@"SubClass_42&Prot_01", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AdbId();

    [GeneratedRegex(@"MTP|MS_COMP_MTP|Class_06&SubClass_01", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MtpId();

    [GeneratedRegex(@"Class_02|Class_0A|VCOM|Preloader|\bMETA\b|\bCOM\d*\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SerialId();

    /// <summary>What a bare interface most likely is, from its hardware/compatible IDs and name.</summary>
    public static BindKind Guess(IEnumerable<string> ids, string name)
    {
        ArgumentNullException.ThrowIfNull(ids);
        string all = string.Join(' ', ids.Append(name ?? string.Empty));
        if (MtpId().IsMatch(all)) return BindKind.Mtp;
        if (FastbootId().IsMatch(all)) return BindKind.Fastboot;
        if (AdbId().IsMatch(all)) return BindKind.Adb;
        if (SerialId().IsMatch(all)) return BindKind.Serial;
        return BindKind.None;
    }

    /// <summary>
    /// Safe to bind on any brand, even one not in the phone table: ADB and Fastboot are Android's own USB class, and a
    /// device that says MS_COMP_MTP asks Windows for its MTP driver by name. A serial port or a guess from the name is not.
    /// </summary>
    public static bool AnyBrand(BindKind kind, IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return kind is BindKind.Adb or BindKind.Fastboot
            || (kind == BindKind.Mtp && ids.Any(i => i is not null && i.Contains("MS_COMP_MTP", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The driver description to pick inside the INF for each kind.</summary>
    public static Regex DescriptionFor(BindKind kind) => kind switch
    {
        BindKind.Mtp => new Regex("MTP", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        BindKind.Serial => new Regex("Serial", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        BindKind.Fastboot => new Regex("Bootloader Interface", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        BindKind.Adb => new Regex("Composite ADB Interface|ADB Interface", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static string Title(BindKind kind) => kind switch
    {
        BindKind.Mtp => "MTP (نقل الملفات): تعريف ويندوز",
        BindKind.Serial => "منفذ COM (VCOM / Preloader / META): تعريف ويندوز",
        BindKind.Fastboot => "Fastboot: التعريف المثبّت",
        BindKind.Adb => "ADB: التعريف المثبّت",
        _ => string.Empty,
    };

    /// <summary>An INF text that is a Google-style ADB/Fastboot driver.</summary>
    public static bool IsAdbInf(string infText)
    {
        ArgumentNullException.ThrowIfNull(infText);
        return infText.Contains("Composite ADB Interface", StringComparison.OrdinalIgnoreCase)
            && infText.Contains("Bootloader Interface", StringComparison.OrdinalIgnoreCase)
            && (infText.Contains("AndroidUsbDeviceClass", StringComparison.OrdinalIgnoreCase) || infText.Contains("WinUSB", StringComparison.OrdinalIgnoreCase));
    }

    [GeneratedRegex(@"!!!|^\S*\s+!\s|Selected Driver|Inf Name|Driver Version|Exit status|Install Device|failed|Error", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Telling();

    [GeneratedRegex(@"VID_04E8|MS_COMP_MTP", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SamsungOrMtp();

    /// <summary>
    /// From the tail of setupapi.dev.log: the last install attempts for Samsung/MTP devices, only the lines that
    /// say what Windows chose and why it failed (at most 30 per attempt).
    /// </summary>
    public static IReadOnlyList<string> SetupApiFailures(IEnumerable<string> lines, int maxSections = 3)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var sections = new List<List<string>>();
        List<string>? cur = null;
        foreach (var l in lines)
        {
            if (l.StartsWith(">>>", StringComparison.Ordinal) && l.Contains('[', StringComparison.Ordinal)) { cur = [l]; continue; }
            if (cur is null) continue;
            cur.Add(l);
            if (l.StartsWith("<<<", StringComparison.Ordinal) && l.Contains('[', StringComparison.Ordinal))
            {
                if (cur.Any(x => SamsungOrMtp().IsMatch(x))) sections.Add(cur);
                cur = null;
            }
        }
        var output = new List<string>();
        foreach (var s in sections.TakeLast(maxSections))
        {
            output.Add(s[0].Trim());
            int n = 0;
            foreach (var l in s.Skip(1))
            {
                if (!Telling().IsMatch(l)) continue;
                output.Add("   " + l.Trim());
                if (++n >= 30) { output.Add("   ..."); break; }
            }
        }
        return output;
    }

    /// <summary>
    /// A device instance ID as the page may send it: printable ASCII without spaces, quotes or '|', bounded.
    /// ('?' and '*' stay allowed: Windows uses them, e.g. SWD\WPDBUSENUM\_??_USBSTOR#…)
    /// </summary>
    public static bool IsValidInstanceId(string? id) =>
        id is { Length: > 3 and <= 256 } && id.All(c => c > ' ' && c < 127 && c is not ('"' or '|'));
}
