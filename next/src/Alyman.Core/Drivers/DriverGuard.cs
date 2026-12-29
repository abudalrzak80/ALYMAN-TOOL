using System.Text.Json;
using System.Text.RegularExpressions;

namespace Alyman.Core.Drivers;

/// <summary>The driver a device has right now, as Windows reports it.</summary>
/// <param name="Inf">The INF in C:\Windows\INF ("oem12.inf" for a package someone installed, "usb.inf" for Windows' own).</param>
/// <param name="Code">Device Manager problem code; 0 = working.</param>
/// <param name="ClassGuid">The device setup class, lower case with braces; empty when unknown.</param>
public sealed record DriverBinding(string Inf, string Description, string Provider, string Version, int Code, string ClassGuid = "");

/// <summary>A phone driver that worked and is kept: the guard puts it back when Windows replaces it.</summary>
/// <param name="Key">The device without its instance part, e.g. "USB\VID_05C6&amp;PID_9008" (an interface keeps its "&amp;MI_01").</param>
public sealed record GuardEntry(string Key, string Label, string Inf, string Description, string Provider, string Version, DateTime LearnedAt);

/// <summary>The guard's memory, kept in Drivers\driver-guard.json (it travels with the shop kit).</summary>
public sealed record GuardFile(int Version, IReadOnlyList<GuardEntry> Entries)
{
    public static GuardFile Empty { get; } = new(1, []);
}

public enum GuardState
{
    /// <summary>The kept driver is the one in use.</summary>
    Protected,
    /// <summary>The same maker's driver, a newer package, works: kept as the new one without asking.</summary>
    Updated,
    /// <summary>Another maker's driver works now (often a flashing tool's own): told, never undone by itself.</summary>
    Other,
    /// <summary>Windows' own driver, or none that works: the kept one goes back (by itself when auto-driver is on).</summary>
    Replaced,
}

/// <summary>
/// The driver guard. Windows Update and Windows' own driver ranking can swap a phone's working vendor driver
/// (Qualcomm, MediaTek, Samsung, ADB…) for a generic one, and the phone is then not seen by the flashing tool.
/// The guard learns each phone driver that works and notices when it was swapped.
/// </summary>
public static partial class DriverGuard
{
    public const string FileName = "driver-guard.json";
    public const int MaxEntries = 400;

    [GeneratedRegex(@"^(USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(&MI_[0-9A-F]{2})?)\\", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceKey();

    [GeneratedRegex(@"^oem\d+\.inf$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OemInf();

    /// <summary>"USB\VID_05C6&amp;PID_9008" from an instance ID; null for anything that is not a USB VID/PID device.</summary>
    public static string? Key(string? instanceId)
    {
        var m = DeviceKey().Match(instanceId ?? string.Empty);
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : null;
    }

    /// <summary>A package someone installed (oemNN.inf), as opposed to one that ships inside Windows.</summary>
    public static bool IsThirdParty(string? inf) => OemInf().IsMatch(inf ?? string.Empty);

    private static bool IsMicrosoft(string? provider) => (provider ?? string.Empty).Trim().StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase);

    private static bool Same(string? a, string? b) => string.Equals((a ?? string.Empty).Trim(), (b ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The MTP (WPD) class: its right driver is Windows' own; a foreign one there is what the MTP repair removes.</summary>
    public const string WpdClass = "{eec5ad98-8080-425f-922a-dabf3de3f69a}";

    /// <summary>
    /// Worth keeping: a working driver from a phone maker or chip vendor, not Windows' own. Never the MTP class
    /// (the MTP repair switches it to Windows' driver on purpose) and never a peripheral of a phone maker
    /// (a Lenovo keyboard, an LG monitor), see <see cref="Alyman.Core.Devices.UsbLinkAdvice.IsPeripheralClass"/>.
    /// </summary>
    public static bool ShouldLearn(DriverBinding now)
    {
        ArgumentNullException.ThrowIfNull(now);
        return now.Code == 0 && IsThirdParty(now.Inf) && !IsMicrosoft(now.Provider) && now.Description.Trim().Length > 0
            && !now.ClassGuid.Equals(WpdClass, StringComparison.OrdinalIgnoreCase)
            && !Alyman.Core.Devices.UsbLinkAdvice.IsPeripheralClass(now.ClassGuid);
    }

    public static GuardState Judge(GuardEntry kept, DriverBinding now)
    {
        ArgumentNullException.ThrowIfNull(kept);
        ArgumentNullException.ThrowIfNull(now);
        if (Same(now.Inf, kept.Inf)) return GuardState.Protected;
        if (now.Code == 0 && ShouldLearn(now)) return Same(now.Provider, kept.Provider) ? GuardState.Updated : GuardState.Other;
        return GuardState.Replaced;
    }

    /// <summary>The file with <paramref name="now"/> kept for <paramref name="key"/>; the same instance when nothing changed.</summary>
    public static GuardFile Learn(GuardFile file, string key, string label, DriverBinding now, DateTime at)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(now);
        var old = file.Entries.FirstOrDefault(e => Same(e.Key, key));
        if (old is not null && Same(old.Inf, now.Inf) && Same(old.Description, now.Description) && Same(old.Version, now.Version)) return file;
        var entry = new GuardEntry(key, label.Length > 0 ? label : old?.Label ?? key, now.Inf, now.Description.Trim(), now.Provider.Trim(), now.Version.Trim(), at);
        var rest = file.Entries.Where(e => !Same(e.Key, key));
        // the newest first; the oldest fall off when the list is full
        return file with { Entries = new[] { entry }.Concat(rest).Take(MaxEntries).ToList() };
    }

    public static GuardFile Forget(GuardFile file, string key)
    {
        ArgumentNullException.ThrowIfNull(file);
        return file with { Entries = file.Entries.Where(e => !Same(e.Key, key)).ToList() };
    }

    /// <summary>The file with the entries of an earlier copy (of this very Windows) that are missing in it.</summary>
    public static GuardFile Join(GuardFile here, GuardFile copy)
    {
        ArgumentNullException.ThrowIfNull(here);
        ArgumentNullException.ThrowIfNull(copy);
        var back = copy.Entries.Where(c => !here.Entries.Any(e => Same(e.Key, c.Key))).ToList();
        return back.Count == 0 ? here : here with { Entries = here.Entries.Concat(back).Take(MaxEntries).ToList() };
    }

    public static GuardEntry? Find(GuardFile file, string? key)
    {
        ArgumentNullException.ThrowIfNull(file);
        return key is null ? null : file.Entries.FirstOrDefault(e => Same(e.Key, key));
    }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string Serialize(GuardFile file) => JsonSerializer.Serialize(file, Options);

    /// <summary>Whether the text is a guard file at all (see <see cref="SafeFile"/>).</summary>
    public static bool IsGood(string json)
    {
        try { return JsonSerializer.Deserialize<GuardFile>(json)?.Entries is not null; }
        catch (JsonException) { return false; }
    }

    /// <summary>Reads the file; anything unreadable or odd counts as empty, and bad entries are dropped.</summary>
    public static GuardFile Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 2 * 1024 * 1024) return GuardFile.Empty;
        try
        {
            var f = JsonSerializer.Deserialize<GuardFile>(json);
            if (f?.Entries is null) return GuardFile.Empty;
            var good = f.Entries.Where(e => e is not null && !string.IsNullOrEmpty(e.Key) && string.Equals(Key(e.Key + "\\x"), e.Key, StringComparison.OrdinalIgnoreCase)
                                            && IsThirdParty(e.Inf) && !string.IsNullOrWhiteSpace(e.Description))
                .Select(e => e with { Key = e.Key.ToUpperInvariant(), Label = e.Label ?? e.Key, Provider = e.Provider ?? string.Empty, Version = e.Version ?? string.Empty })
                .Take(MaxEntries).ToList();
            return new GuardFile(1, good);
        }
        catch (JsonException) { return GuardFile.Empty; }
    }
}
