using System.Text;
using System.Text.RegularExpressions;

namespace Alyman.Core.Phone;

public enum AdbState
{
    Unknown,
    Device,
    Unauthorized,
    Offline,
    Recovery,
    Sideload,
    Bootloader,
    NoPermissions,
}

/// <summary>One line of <c>adb devices -l</c>.</summary>
public sealed record AdbDevice(string Serial, AdbState State, string Model, string Product, string DeviceName, string TransportId)
{
    /// <summary>adb answers shell commands in these states.</summary>
    public bool Usable => State is AdbState.Device or AdbState.Recovery;
}

public static partial class AdbParse
{
    [GeneratedRegex(@"^\[([^\]]+)\]:\s*\[(.*)\]\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex PropLine();

    [GeneratedRegex(@"'([^']*)'", RegexOptions.CultureInvariant)]
    private static partial Regex Quoted();

    /// <summary>Parses <c>adb devices</c> or <c>adb devices -l</c>.</summary>
    public static IReadOnlyList<AdbDevice> Devices(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var list = new List<AdbDevice>();
        foreach (var raw in lines)
        {
            var line = raw?.Trim() ?? string.Empty;
            if (line.Length == 0 || line.StartsWith('*') || line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase))
                continue;
            var tok = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tok.Length < 2) continue;
            AdbState state = tok[1].ToLowerInvariant() switch
            {
                "device" => AdbState.Device,
                "unauthorized" => AdbState.Unauthorized,
                "offline" => AdbState.Offline,
                "recovery" => AdbState.Recovery,
                "sideload" => AdbState.Sideload,
                "bootloader" => AdbState.Bootloader,
                "no" when tok.Length > 2 && tok[2].StartsWith("permissions", StringComparison.OrdinalIgnoreCase) => AdbState.NoPermissions,
                _ => AdbState.Unknown,
            };
            if (state == AdbState.Unknown) continue;   // not a device line (adb warnings and the like)
            string Get(string key)
            {
                foreach (var t in tok)
                    if (t.StartsWith(key + ":", StringComparison.Ordinal)) return t[(key.Length + 1)..];
                return string.Empty;
            }
            list.Add(new AdbDevice(tok[0], state, Get("model").Replace('_', ' '), Get("product"), Get("device"), Get("transport_id")));
        }
        return list;
    }

    /// <summary>Parses <c>adb shell getprop</c>: lines like <c>[ro.product.model]: [SM-A515F]</c>.</summary>
    public static IReadOnlyDictionary<string, string> Getprop(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in lines)
        {
            if (raw is null) continue;
            var m = PropLine().Match(raw);
            if (m.Success) d[m.Groups[1].Value] = m.Groups[2].Value.Trim();
        }
        return d;
    }

    /// <summary>
    /// IMEI from <c>adb shell service call iphonesubinfo N</c>. The digits sit in the
    /// quoted text column of the parcel dump, e.g. <c>'3.5.4.1.2.3.'</c>.
    /// Android 10 and newer refuse this without privileges; then the result is empty.
    /// </summary>
    public static string ImeiFromServiceCall(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var sb = new StringBuilder();
        foreach (Match m in Quoted().Matches(string.Join("\n", lines)))
            foreach (char c in m.Groups[1].Value)
                if (c is >= '0' and <= '9') sb.Append(c);
        return sb.Length >= 14 ? sb.ToString(0, Math.Min(15, sb.Length)) : string.Empty;
    }

    /// <summary>Parses <c>fastboot getvar all</c>: lines like <c>(bootloader) product: lavender</c>.</summary>
    public static IReadOnlyDictionary<string, string> FastbootVars(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in lines)
        {
            if (raw is null) continue;
            var line = raw.Trim();
            if (line.StartsWith("(bootloader)", StringComparison.OrdinalIgnoreCase))
                line = line["(bootloader)".Length..].Trim();
            // the key runs up to the first ": " (keys like partition-size:boot_a have a colon inside)
            int i = line.IndexOf(": ", StringComparison.Ordinal);
            if (i < 1) continue;
            string key = line[..i].Trim();
            if (key.Contains(' ', StringComparison.Ordinal)) continue;   // "Finished. Total time: ..." and similar
            d.TryAdd(key, line[(i + 2)..].Trim());
        }
        return d;
    }
}

/// <summary>Checks an IMEI's last digit (Luhn).</summary>
public static class Imei
{
    public static bool IsValid(string? imei)
    {
        if (imei is null || imei.Length != 15 || !imei.All(char.IsAsciiDigit)) return false;
        int sum = 0;
        for (int i = 0; i < 15; i++)
        {
            int d = imei[i] - '0';
            if (i % 2 == 1) { d *= 2; if (d > 9) d -= 9; }
            sum += d;
        }
        return sum % 10 == 0;
    }

    /// <summary>The first property that holds 14+ digits (comma separated lists take the first).</summary>
    public static string FromProps(IReadOnlyDictionary<string, string> props)
    {
        ArgumentNullException.ThrowIfNull(props);
        foreach (var k in new[] { "ril.gsm.imei", "persist.radio.imei", "gsm.imei", "ro.ril.oem.imei", "persist.sys.imei1" })
        {
            if (!props.TryGetValue(k, out var v)) continue;
            var first = new string(v.Where(c => char.IsAsciiDigit(c) || c == ',').ToArray()).Split(',')[0];
            if (first.Length >= 14) return first;
        }
        return string.Empty;
    }
}
