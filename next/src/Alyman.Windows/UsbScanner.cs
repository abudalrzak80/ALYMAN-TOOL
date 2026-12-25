using System.Text.RegularExpressions;
using Alyman.Core.Devices;

namespace Alyman.Windows;

/// <summary>A USB device Windows sees right now.</summary>
/// <param name="ErrorCode">Device Manager problem code; 0 = the driver is loaded and working.</param>
/// <param name="Phone">Brand and mode when it is a phone (or a phone in a flash mode).</param>
/// <param name="Model">The model the phone reports over USB (e.g. "RMX3941"); empty when it says nothing new.</param>
public sealed record UsbDevice(string InstanceId, string Name, int ErrorCode, string ComPort, PhoneMode? Phone, string Model = "")
{
    public bool DriverOk => ErrorCode == 0;
}

/// <summary>
/// Lists USB devices straight from the Plug and Play manager (a few milliseconds). It used to ask WMI every few
/// seconds, and WMI reads every property of every device of the PC each time: that is what made the whole PC hitch.
/// </summary>
public static partial class UsbScanner
{
    [GeneratedRegex(@"\((COM\d+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex ComPort();

    public static IReadOnlyList<UsbDevice> Scan()
    {
        var list = new List<UsbDevice>();
        foreach (string id in DeviceProps.PresentIds())
        {
            if (!id.StartsWith("USB", StringComparison.OrdinalIgnoreCase)) continue;
            if (DeviceProps.Look(id) is not { } d) continue;                   // left between the two calls
            var com = ComPort().Match(d.Name);
            var phone = PhoneOf(id);
            string model = phone is null ? string.Empty : PhoneNames.Model(DeviceProps.BusReportedName(id), d.Name);
            // a modem (Samsung's "SAMSUNG Mobile USB Modem", also in Download mode) has no "(COMx)" in its name:
            // its port is only in the registry
            string port = com.Success ? com.Groups[1].Value : phone is null ? string.Empty : PortName(id);
            list.Add(new UsbDevice(id, d.Name, d.Code, port, phone, model));
        }
        // always in the same order, so "nothing changed" is seen as such
        list.Sort((a, b) => string.CompareOrdinal(a.InstanceId, b.InstanceId));
        return list;
    }

    // what a device says it can do never changes while Windows knows it by this ID: asked once, not at every look
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<string>> Said = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Which phone and mode this USB device is: by its number, else by Android's own USB class (any brand). Null for anything else.</summary>
    public static PhoneMode? PhoneOf(string instanceId)
    {
        if (PhoneModes.Identify(instanceId) is { Service: true } sure) return sure;
        if (Said.Count > 2000) Said.Clear();
        if (!Said.TryGetValue(instanceId, out var ids))
        {
            ids = DeviceProps.CompatibleIds(instanceId);
            if (ids.Count > 0) Said[instanceId] = ids;       // nothing yet: Windows may still be reading the device
        }
        return PhoneModes.Identify(instanceId, ids);
    }

    /// <summary>The COM port Windows gave a device (Enum\…\Device Parameters\PortName); empty when it has none.</summary>
    private static string PortName(string instanceId)
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + instanceId + @"\Device Parameters");
            return k?.GetValue("PortName") is string p && p.StartsWith("COM", StringComparison.OrdinalIgnoreCase) && p.Length <= 7 && int.TryParse(p.AsSpan(3), out _)
                ? p.ToUpperInvariant() : string.Empty;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException) { return string.Empty; }
    }

    /// <summary>Only phones and phone flash modes; the hub, mouse and keyboard are left out.</summary>
    public static IReadOnlyList<UsbDevice> ScanPhones() => Scan().Where(d => d.Phone is not null).ToList();
}
