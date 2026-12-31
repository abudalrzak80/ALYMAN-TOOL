using System.Globalization;
using Alyman.Core.Devices;
using Alyman.Core.Drivers;

namespace Alyman.Core.Pc;

/// <summary>How the last «عرّف كل شي» went, kept for the first page.</summary>
/// <param name="Fixed">Devices that had no working driver and have one now.</param>
/// <param name="ModesReady">Phone modes Windows has a driver for now, of <paramref name="ModesAll"/>.</param>
/// <param name="Left">Names of the devices that still have none.</param>
/// <param name="Online">False when it could only use what the shop has.</param>
public sealed record AllResult(DateTime At, int Fixed, int ModesReady, int ModesAdded, int ModesAll, IReadOnlyList<string> Left, bool Restart, bool Online);

/// <summary>
/// The rules of «عرّف كل شي»: one button that gives a driver to every phone and every part of the PC that has none. It
/// never replaces a driver that works (that is the technician's choice, in the PC page), never writes firmware, and
/// never switches on what somebody switched off.
/// </summary>
public static class OneButton
{
    public const string Look = "look", Phones = "phones", Modes = "modes", Pc = "pc", Check = "check";

    public static IReadOnlyList<JobStep> Steps { get; } =
    [
        new(Look, "نظرة على الكمبيوتر والموصول"),
        new(Phones, "الجوالات الموصولة"),
        new(Modes, "أوضاع كل الجوالات"),
        new(Pc, "قطع الكمبيوتر"),
        new(Check, "التأكد من مدير الأجهزة"),
    ];

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>The PC's parts to find a driver for: those without a working one, and a screen that runs on Windows' plain driver.</summary>
    public static IReadOnlyList<PcPart> Lacking(IEnumerable<PcPart> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        return parts.Where(IsLacking).ToList();
    }

    public static bool IsLacking(PcPart p)
    {
        ArgumentNullException.ThrowIfNull(p);
        return PcParts.Need(p) switch
        {
            PartNeed.Missing => true,
            PartNeed.Generic => p.Class.Equals("Display", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    /// <summary>What was found that may go in without asking: only for a part that lacks a driver, and nothing with a risk.</summary>
    public static IReadOnlyList<PcDriverUpdate> Pick(IEnumerable<PcDriverUpdate> found, IEnumerable<PcPart> lacking)
    {
        ArgumentNullException.ThrowIfNull(found);
        ArgumentNullException.ThrowIfNull(lacking);
        var ids = lacking.Select(p => p.InstanceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return found.Where(u => u.Advice == UpdateAdvice.Recommended && u.Parts is { } mine && mine.Any(ids.Contains)).ToList();
    }

    /// <summary>A phone, a flash mode or a repair cable, not a part of the PC.</summary>
    public static bool IsPhone(string instanceId, IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(instanceId);
        ArgumentNullException.ThrowIfNull(ids);
        if (PhoneModes.Identify(instanceId, [.. ids]) is not null) return true;
        string[] parts = instanceId.Split('\\');
        return parts.Length > 1 && parts[0].Equals("USB", StringComparison.OrdinalIgnoreCase) && Mtp.IsPhoneUsbKey(parts[1]);
    }

    /// <summary>A mark a driver may take away: not one that asks for a restart, the BIOS or another cable, and not a device switched off on purpose.</summary>
    public static bool MayHeal(int code) => code is not (0 or 22) && AutoHeal.NeedsDriverWork(AutoHeal.ActionFor(code));

    /// <summary>The whole result in one line.</summary>
    public static string Say(AllResult r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var says = new List<string>();
        if (r.Fixed > 0) says.Add(r.Fixed switch { 1 => "جهاز واحد أخد تعريفه", 2 => "جهازين أخدوا تعريفهم", <= 10 => N(r.Fixed) + " أجهزة أخدت تعريفها", _ => N(r.Fixed) + " جهاز أخد تعريفه" });
        if (r.Left.Count == 0) says.Add(r.Fixed > 0 ? "وما ضل شي بلا تعريف" : "كل قطع الكمبيوتر والجوالات الموصولة معرّفة");
        else says.Add("ضل بلا تعريف: " + string.Join("، ", r.Left.Take(4)) + (r.Left.Count > 4 ? " و" + N(r.Left.Count - 4) + " غيرهم" : string.Empty));
        if (r.ModesAll > 0) says.Add("أوضاع الجوالات الجاهزة " + N(r.ModesReady) + " من " + N(r.ModesAll));
        return string.Join(" · ", says);
    }
}
