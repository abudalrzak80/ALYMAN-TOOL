using System.Globalization;
using System.Text.RegularExpressions;

namespace Alyman.Core.Devices;

/// <summary>
/// A parsed Windows USB device instance ID, for example
/// <c>USB\VID_0E8D&amp;PID_2000&amp;MI_01\5&amp;1A2B&amp;0&amp;1</c>.
/// </summary>
public sealed partial record UsbId(ushort Vid, ushort? Pid, int? Interface, string Serial)
{
    [GeneratedRegex(@"VID_([0-9A-F]{4})(?:&PID_([0-9A-F]{4}))?(?:&MI_([0-9A-F]{2}))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HardwarePart();

    public string VidHex => Vid.ToString("X4", CultureInfo.InvariantCulture);
    public string? PidHex => Pid?.ToString("X4", CultureInfo.InvariantCulture);

    /// <summary>Returns null when the text holds no VID (not a USB device, or empty).</summary>
    public static UsbId? TryParse(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            return null;
        var m = HardwarePart().Match(instanceId);
        if (!m.Success)
            return null;
        ushort vid = ushort.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        ushort? pid = m.Groups[2].Success ? ushort.Parse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) : null;
        int? mi = m.Groups[3].Success ? int.Parse(m.Groups[3].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) : null;
        // USB\<hardware part>\<serial or Windows-made instance path>
        var parts = instanceId.Split('\\');
        string serial = parts.Length >= 3 ? parts[^1] : string.Empty;
        return new UsbId(vid, pid, mi, serial);
    }
}
