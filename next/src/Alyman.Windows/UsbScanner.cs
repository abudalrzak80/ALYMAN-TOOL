using System.Management;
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

/// <summary>Lists USB devices through WMI. Cheap enough to poll about once a second.</summary>
public static partial class UsbScanner
{
    [GeneratedRegex(@"\((COM\d+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex ComPort();

    public static IReadOnlyList<UsbDevice> Scan()
    {
        var list = new List<UsbDevice>();
        // WQL LIKE: one filter on the WMI side instead of reading every PnP device
        using var q = new ManagementObjectSearcher("SELECT DeviceID, Name, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE DeviceID LIKE 'USB%'");
        using var all = q.Get();
        foreach (ManagementBaseObject o in all)
        {
            using (o)
            {
                string id = o["DeviceID"] as string ?? string.Empty;
                string name = o["Name"] as string ?? string.Empty;
                int err = o["ConfigManagerErrorCode"] is uint u ? (int)u : 0;
                var com = ComPort().Match(name);
                var phone = PhoneModes.Identify(id);
                string model = phone is null ? string.Empty : PhoneNames.Model(DeviceProps.BusReportedName(id), name);
                list.Add(new UsbDevice(id, name, err, com.Success ? com.Groups[1].Value : string.Empty, phone, model));
            }
        }
        return list;
    }

    /// <summary>Only phones and phone flash modes; the hub, mouse and keyboard are left out.</summary>
    public static IReadOnlyList<UsbDevice> ScanPhones() => Scan().Where(d => d.Phone is not null).ToList();
}
