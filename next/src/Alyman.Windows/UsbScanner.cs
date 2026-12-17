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
                // a modem (Samsung's "SAMSUNG Mobile USB Modem", also in Download mode) has no "(COMx)" in its name:
                // its port is only in the registry
                string port = com.Success ? com.Groups[1].Value : phone is null ? string.Empty : PortName(id);
                list.Add(new UsbDevice(id, name, err, port, phone, model));
            }
        }
        return list;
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
