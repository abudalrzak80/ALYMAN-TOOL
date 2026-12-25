using System.Globalization;
using System.Text.RegularExpressions;

namespace Alyman.Core.Pc;

/// <summary>What the first repair step does for a Device Manager problem code (from v10 $DevCodes).</summary>
public enum HealAction
{
    /// <summary>Remove the device entry and rescan: Windows sets it up again.</summary>
    Reinstall,
    /// <summary>Drop class filters whose driver service no longer exists (Code 19, 31, 32, 39).</summary>
    Filters,
    Enable,
    Restart,
    /// <summary>No driver (28) or a blocked one (48): go straight to finding a driver.</summary>
    Driver,
    /// <summary>Unsigned driver (52): a signed one is needed.</summary>
    Sign,
    Reboot,
    Bios,
    /// <summary>Not a driver problem: unplug and plug back.</summary>
    Replug,
}

/// <summary>A device no step could fix: kept so the right driver can be found later.</summary>
public sealed record NeededDriver(string Id, string Name, string Mode, IReadOnlyList<string> Hw, string State, DateTime At, string Catalog);

/// <summary>
/// Auto-heal (ported from v10 "AUTO-HEAL"): every broken device gets, in order, the repair that matches its code,
/// a trusted Windows driver bound to a known interface, a driver from the shop's own Drivers folder that names this
/// exact device, and the official driver Windows Update has for this exact hardware ID. Each step is checked
/// against Device Manager. The pure rules live here; the Windows side runs them.
/// </summary>
public static partial class AutoHeal
{
    /// <summary>
    /// Living next to other flashing tools (Chimera, Pandora, TFT, UnlockTool…): what ALYMAN may do by itself, when
    /// nobody clicked. A phone that has a driver (working or failing) may be in another tool's hands right now, and
    /// removing, restarting or rebinding it would cut that tool off; only a phone with no driver at all (codes 1, 28)
    /// is given one. Anything that is not a phone is repaired as before.
    /// </summary>
    /// <param name="ids">The device's IDs: an ADB, Fastboot or MTP part of a brand nobody listed is a phone too.</param>
    public static bool AutoMayTouch(string? instanceId, int code, IEnumerable<string>? ids = null) =>
        Alyman.Core.Devices.PhoneModes.Identify(instanceId, ids) is null || code is 1 or 28;

    /// <summary>
    /// Whether the driver guard may put a kept driver back by itself: never on a phone in a flash mode whose current
    /// driver works (a flashing tool may have chosen it and be using it now). A driver that does not work is fair game.
    /// </summary>
    public static bool AutoMayRestore(bool service, bool working) => !(service && working);

    public static HealAction ActionFor(int code) => code switch
    {
        14 or 21 or 38 or 46 or 54 or 56 => HealAction.Reboot,
        29 or 35 or 36 => HealAction.Bios,
        34 or 45 or 47 or 49 or 51 or 53 => HealAction.Replug,
        19 or 31 or 32 or 39 => HealAction.Filters,
        22 => HealAction.Enable,
        44 => HealAction.Restart,
        28 or 48 => HealAction.Driver,
        52 => HealAction.Sign,
        _ => HealAction.Reinstall,
    };

    /// <summary>False when no driver can help: a restart, the BIOS or the cable is the answer.</summary>
    public static bool NeedsDriverWork(HealAction a) => a is not (HealAction.Reboot or HealAction.Bios or HealAction.Replug);

    public static string Advice(HealAction a) => a switch
    {
        HealAction.Reboot => "الحل: إعادة تشغيل الكمبيوتر",
        HealAction.Bios => "الحل: من إعدادات BIOS",
        _ => "الحل: افصله ورجّع وصّله، أو بدّل الكابل أو المنفذ",
    };

    [GeneratedRegex(@"^USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex UsbVidPid();

    [GeneratedRegex(@"^(USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(?:&MI_[0-9A-F]{2})?)", RegexOptions.CultureInvariant)]
    private static partial Regex UsbKey();

    [GeneratedRegex(@"^(PCI\\VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4})", RegexOptions.CultureInvariant)]
    private static partial Regex PciKey();

    /// <summary>Class-style IDs every device of a kind shares: matching them would pull in unrelated drivers.</summary>
    [GeneratedRegex(@"\\(?:CLASS_|CC_)|COMPOSITE|GENERIC|^USB\\ROOT_HUB|^\*", RegexOptions.CultureInvariant)]
    private static partial Regex TooGeneric();

    [GeneratedRegex(@"&REV_[0-9A-F]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Rev();

    /// <summary>Hardware then compatible IDs, de-duplicated; a bare USB device falls back to VID/PID from its instance ID.</summary>
    public static IReadOnlyList<string> Ids(IEnumerable<string> hardwareAndCompatible, string instanceId)
    {
        ArgumentNullException.ThrowIfNull(hardwareAndCompatible);
        var ids = new List<string>();
        foreach (var x in hardwareAndCompatible)
            if (!string.IsNullOrWhiteSpace(x) && !ids.Contains(x.Trim(), StringComparer.OrdinalIgnoreCase)) ids.Add(x.Trim());
        if (ids.Count == 0 && UsbVidPid().Match(instanceId ?? string.Empty) is { Success: true } m) ids.Add(m.Value.ToUpperInvariant());
        return ids;
    }

    /// <summary>The forms worth looking for inside an INF: USB VID/PID (with and without the interface), PCI VEN/DEV, or a specific whole ID.</summary>
    public static IReadOnlyList<string> Keys(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var keys = new List<string>();
        void Add(string k) { if (!keys.Contains(k, StringComparer.Ordinal)) keys.Add(k); }
        foreach (var raw in ids)
        {
            string u = raw.Trim().ToUpperInvariant();
            if (UsbKey().Match(u) is { Success: true } usb) Add(usb.Groups[1].Value);
            else if (PciKey().Match(u) is { Success: true } pci) Add(pci.Groups[1].Value);
            else if (u.Length > 8 && u.Contains('\\', StringComparison.Ordinal) && !TooGeneric().IsMatch(u)) Add(u);
        }
        return keys;
    }

    /// <summary>
    /// True when the INF names one of the keys as a whole ID: the character after it may not continue an ID
    /// (so PID_2000 does not match PID_20001 and VEN_8086&amp;DEV_1234 does not match DEV_12345).
    /// </summary>
    public static bool InfNames(string infText, IReadOnlyList<string> keys)
    {
        ArgumentNullException.ThrowIfNull(infText);
        ArgumentNullException.ThrowIfNull(keys);
        foreach (var k in keys)
        {
            int at = 0;
            while ((at = infText.IndexOf(k, at, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                int end = at + k.Length;
                bool before = at == 0 || !IdChar(infText[at - 1]);
                bool after = end >= infText.Length || !char.IsAsciiLetterOrDigit(infText[end]) && infText[end] != '_';
                if (before && after) return true;
                at = end;
            }
        }
        return false;
    }

    private static bool IdChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '\\' or '&';

    /// <summary>A Windows Update driver is for this device only when its hardware ID is one of the device's own IDs.</summary>
    public static bool WuMatches(string? driverHardwareId, IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return !string.IsNullOrWhiteSpace(driverHardwareId) && ids.Any(i => i.Trim().Equals(driverHardwareId.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The Microsoft Update Catalog search for the device's first ID, without the revision.</summary>
    public static string CatalogUrl(string hardwareId)
    {
        ArgumentNullException.ThrowIfNull(hardwareId);
        return "https://www.catalog.update.microsoft.com/Search.aspx?q=" + Uri.EscapeDataString(Rev().Replace(hardwareId.Trim(), string.Empty));
    }

    /// <summary>The list with this device's record replaced (or added).</summary>
    public static IReadOnlyList<NeededDriver> Remember(IEnumerable<NeededDriver> list, NeededDriver item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return [.. Forget(list, item.Id), item];
    }

    /// <summary>The list without this device.</summary>
    public static IReadOnlyList<NeededDriver> Forget(IEnumerable<NeededDriver> list, string id)
    {
        ArgumentNullException.ThrowIfNull(list);
        return list.Where(x => !x.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>"Code 28" style text for a state the log shows.</summary>
    public static string State(int? code) => code switch
    {
        null => "gone",
        0 => "ok",
        _ => "code " + code.Value.ToString(CultureInfo.InvariantCulture),
    };
}
