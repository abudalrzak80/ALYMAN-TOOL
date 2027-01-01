using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Alyman.Core.Devices;
using Microsoft.Win32.SafeHandles;

namespace Alyman.Windows;

/// <summary>
/// Reads a phone's USB link from its hub, the way Microsoft's USBView does: the speed it runs at
/// (IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX, and …_EX_V2 for USB 3) and whether the socket and the phone can do USB 3.
/// Read-only. Anything that cannot be read is left unknown; it never throws.
/// </summary>
public static class UsbLinkReader
{
    // GUID_DEVINTERFACE_USB_HUB
    private static Guid _hubInterface = new("f18a0e88-c30c-11d0-8815-00a0c906bed8");
    private const uint IoctlConnectionInfoEx = 0x220448;     // CTL_CODE(FILE_DEVICE_USB, 274, METHOD_BUFFERED, FILE_ANY_ACCESS)
    private const uint IoctlConnectionInfoExV2 = 0x22045C;   // … 279 …
    private const uint IoctlPortConnector = 0x220458;        // … 278 …

    /// <summary>A link does not change while the phone stays plugged in: read once per connection.</summary>
    private static readonly ConcurrentDictionary<string, UsbLinkFacts> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How often a device that is still plugged in gave no answer: after three times its hub is left alone.</summary>
    private static readonly ConcurrentDictionary<string, int> Failed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Forgets the links of devices that are gone, so the next plug-in is read again.</summary>
    public static void Keep(IEnumerable<string> present)
    {
        var keep = new HashSet<string>(present, StringComparer.OrdinalIgnoreCase);
        foreach (var k in Cache.Keys) if (!keep.Contains(k)) Cache.TryRemove(k, out _);
        foreach (var k in Failed.Keys) if (!keep.Contains(k)) Failed.TryRemove(k, out _);
    }

    /// <param name="ask">False: only what is known already, the hub is not asked (a flashing tool is at work).</param>
    public static UsbLinkFacts Read(string instanceId, bool ask = true)
    {
        if (Cache.TryGetValue(instanceId, out var known)) return known;
        if (!ask || Failed.GetValueOrDefault(instanceId) >= 3) return new UsbLinkFacts(UsbSpeed.Unknown, null, null, null);
        var facts = ReadNow(instanceId);
        if (facts.Speed != UsbSpeed.Unknown) Cache[instanceId] = facts;
        else Failed.AddOrUpdate(instanceId, 1, (_, n) => n + 1);
        return facts;
    }

    private static UsbLinkFacts ReadNow(string instanceId)
    {
        var unknown = new UsbLinkFacts(UsbSpeed.Unknown, null, null, null);
        try
        {
            if (!DeviceProps.Locate(instanceId, out uint node)) return unknown;
            // an interface (…&MI_01) sits under the phone's own USB node; that node sits on a hub port
            for (int up = 0; up < 4; up++)
            {
                if (!DeviceProps.Parent(node, out uint parent, out string parentId)) return unknown;
                if (IsHub(parent, parentId)) return FromHub(parentId, node);
                node = parent;
            }
            return unknown;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ExternalException or ArgumentException) { return unknown; }
    }

    /// <summary>
    /// The devices that look like phones by their maker's ID but are not: a keyboard, mouse, monitor hub or camera.
    /// When any part of a device is a peripheral class (or the device is a hub), its whole key is in the set.
    /// </summary>
    public static HashSet<string> NotPhones(IEnumerable<string> instanceIds) =>
        instanceIds.Where(id => UsbLinkAdvice.IsPeripheralClass(DeviceProps.ClassGuid(id)) || IsHubDevice(id))
            .Select(UsbLinkAdvice.PhoneKey).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when the device itself is a USB hub (a monitor's or a dock's built-in hub).</summary>
    public static bool IsHubDevice(string instanceId) =>
        DeviceProps.Locate(instanceId, out uint dev) && IsHub(dev, instanceId);

    private static bool IsHub(uint dev, string id)
    {
        if (id.StartsWith(@"USB\ROOT_HUB", StringComparison.OrdinalIgnoreCase)) return true;
        string service = DeviceProps.Service(dev) ?? string.Empty;
        return service.Equals("USBHUB3", StringComparison.OrdinalIgnoreCase) || service.Equals("usbhub", StringComparison.OrdinalIgnoreCase);
    }

    private static UsbLinkFacts FromHub(string hubId, uint node)
    {
        bool throughHub = !hubId.StartsWith(@"USB\ROOT_HUB", StringComparison.OrdinalIgnoreCase);
        if (DeviceProps.Address(node) is not { } port || port == 0) return new UsbLinkFacts(UsbSpeed.Unknown, throughHub, null, null);
        string? path = HubPath(hubId);
        if (path is null) return new UsbLinkFacts(UsbSpeed.Unknown, throughHub, null, null);
        using var hub = Open(path);
        if (hub.IsInvalid) return new UsbLinkFacts(UsbSpeed.Unknown, throughHub, null, null);

        // USB_NODE_CONNECTION_INFORMATION_EX is packed: ConnectionIndex (4), device descriptor (18),
        // CurrentConfigurationValue (1), Speed (1) at offset 23, … ; room is left for the pipe list
        var ex = new byte[512];
        BitConverter.TryWriteBytes(ex.AsSpan(0, 4), port);
        byte? speed = Native.DeviceIoControl(hub, IoctlConnectionInfoEx, ex, ex.Length, ex, ex.Length, out _, IntPtr.Zero) ? ex[23] : null;
        var more = More(hub, port);
        // a USB 3 phone on a port that is USB 2: whether the socket could do more is known by its other half
        bool? other = more is { } m && (m.Protocols & 4) == 0 && (m.Flags & 2) != 0 ? OtherHalfUsb3(hub, port) : null;
        return UsbLinkFacts.From(speed, more, other, throughHub);
    }

    private static SafeFileHandle Open(string hub) => Native.CreateFileW(hub, Native.GenericWrite, Native.FileShareWrite, IntPtr.Zero, Native.OpenExisting, 0, IntPtr.Zero);

    /// <summary>USB_NODE_CONNECTION_INFORMATION_EX_V2 (Windows 8 and later): ConnectionIndex, Length, SupportedUsbProtocols, Flags.</summary>
    private static (uint Protocols, uint Flags)? More(SafeFileHandle hub, uint port)
    {
        var v2 = new byte[16];
        BitConverter.TryWriteBytes(v2.AsSpan(0, 4), port);
        BitConverter.TryWriteBytes(v2.AsSpan(4, 4), 16u);
        BitConverter.TryWriteBytes(v2.AsSpan(8, 4), 7u);      // the caller understands USB 1.1, 2.0 and 3.0
        return Native.DeviceIoControl(hub, IoctlConnectionInfoExV2, v2, v2.Length, v2, v2.Length, out _, IntPtr.Zero)
            ? (BitConverter.ToUInt32(v2, 8), BitConverter.ToUInt32(v2, 12)) : null;
    }

    /// <summary>
    /// Whether the other port of the same socket is USB 3. USB_PORT_CONNECTOR_PROPERTIES is packed: ConnectionIndex,
    /// ActualLength, UsbPortProperties (4 each), CompanionIndex (2), CompanionPortNumber (2), then the name of the hub that
    /// port is on, empty when it is this one.
    /// </summary>
    private static bool? OtherHalfUsb3(SafeFileHandle hub, uint port)
    {
        var b = new byte[1024];
        BitConverter.TryWriteBytes(b.AsSpan(0, 4), port);
        if (!Native.DeviceIoControl(hub, IoctlPortConnector, b, b.Length, b, b.Length, out int got, IntPtr.Zero) || got < 16) return null;
        uint companion = BitConverter.ToUInt16(b, 14);
        if (companion == 0) return false;                     // the socket has this port only
        string name = System.Text.Encoding.Unicode.GetString(b, 16, (Math.Min(got, b.Length) - 16) & ~1).Split('\0')[0];
        if (name.Length == 0) return Has3(More(hub, companion));
        using var other = Open(name.StartsWith(@"\\", StringComparison.Ordinal) ? name : @"\\.\" + (name.StartsWith(@"\??\", StringComparison.Ordinal) ? name[4..] : name));
        return other.IsInvalid ? null : Has3(More(other, companion));
        static bool? Has3((uint Protocols, uint Flags)? m) => m is { } x ? (x.Protocols & 4) != 0 : null;
    }

    private static string? HubPath(string hubId)
    {
        if (Native.CM_Get_Device_Interface_List_SizeW(out uint len, ref _hubInterface, hubId, 0) != 0 || len <= 1 || len > 32768) return null;
        var buf = new char[len];
        if (Native.CM_Get_Device_Interface_ListW(ref _hubInterface, hubId, buf, len, 0) != 0) return null;
        string first = new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        return first.Length > 0 ? first : null;
    }

    private static class Native
    {
        public const uint GenericWrite = 0x40000000, FileShareWrite = 0x2, OpenExisting = 3;

        public static int CM_Get_Device_Interface_List_SizeW(out uint length, ref Guid interfaceClass, string deviceId, uint flags) =>
            DeviceProps.Native.CM_Get_Device_Interface_List_SizeW(out length, ref interfaceClass, deviceId, flags);

        public static int CM_Get_Device_Interface_ListW(ref Guid interfaceClass, string deviceId, char[] buffer, uint length, uint flags) =>
            DeviceProps.Native.CM_Get_Device_Interface_ListW(ref interfaceClass, deviceId, buffer, length, flags);

#pragma warning disable SYSLIB1054 // two plain calls; LibraryImport would need unsafe code for the whole project
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);
#pragma warning restore SYSLIB1054
    }
}
