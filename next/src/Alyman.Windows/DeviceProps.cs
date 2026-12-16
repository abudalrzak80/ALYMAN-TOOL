using System.Runtime.InteropServices;
using System.Text;

namespace Alyman.Windows;

/// <summary>Reads a device's properties straight from the Plug and Play manager (cfgmgr32). Read-only, cheap.</summary>
public static class DeviceProps
{
    // DEVPKEY_Device_BusReportedDeviceDesc: the product string the device itself reports over USB
    private static readonly Native.PropKey BusReported = new() { fmtid = new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), pid = 4 };

    /// <summary>The name the device reports over USB (e.g. "RMX3941"); null when not present or not readable.</summary>
    public static string? BusReportedName(string instanceId)
    {
        if (string.IsNullOrEmpty(instanceId) || !OperatingSystem.IsWindows()) return null;
        if (Native.CM_Locate_DevNodeW(out uint dev, instanceId, 0) != 0) return null;   // CM_LOCATE_DEVNODE_NORMAL: present devices only
        var key = BusReported;
        uint size = 0;
        int cr = Native.CM_Get_DevNode_PropertyW(dev, ref key, out _, null, ref size, 0);
        if (cr != Native.CrBufferSmall || size is 0 or > 4096) return null;
        var buf = new byte[size];
        if (Native.CM_Get_DevNode_PropertyW(dev, ref key, out uint type, buf, ref size, 0) != 0 || type != Native.DevPropTypeString) return null;
        return Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0').Trim();
    }

    private static readonly Guid DriverProps = new("a8b865dd-2e3d-4094-ad97-e593a70c75d6");
    private static readonly Guid DeviceBase = new("a45c254e-df1c-4efd-8020-67d146a850e0");
    private static Native.PropKey Key(Guid g, uint pid) => new() { fmtid = g, pid = pid };

    /// <summary>The driver a present device has now (DEVPKEY_Device_DriverInfPath, Desc, Provider, Version). Null when not present.</summary>
    public static Alyman.Core.Drivers.DriverBinding? Binding(string instanceId, int code)
    {
        if (!Locate(instanceId, out uint dev)) return null;
        return new Alyman.Core.Drivers.DriverBinding(
            String(dev, Key(DriverProps, 5)) ?? string.Empty,
            String(dev, Key(DriverProps, 4)) ?? string.Empty,
            String(dev, Key(DriverProps, 9)) ?? string.Empty,
            String(dev, Key(DriverProps, 3)) ?? string.Empty,
            code,
            ClassGuid(dev));
    }

    /// <summary>DEVPKEY_Device_ClassGuid as "{…}" in lower case; empty when unknown.</summary>
    public static string ClassGuid(string instanceId) => Locate(instanceId, out uint dev) ? ClassGuid(dev) : string.Empty;

    private static string ClassGuid(uint dev)
    {
        var raw = Raw(dev, Key(DeviceBase, 10), Native.DevPropTypeGuid);
        return raw is { Length: 16 } ? new Guid(raw).ToString("B") : string.Empty;
    }

    /// <summary>The device's hardware IDs, most specific first (DEVPKEY_Device_HardwareIds). Empty when not present.</summary>
    public static IReadOnlyList<string> HardwareIds(string instanceId)
    {
        if (!Locate(instanceId, out uint dev)) return [];
        var raw = Raw(dev, Key(DeviceBase, 3), Native.DevPropTypeStringList);
        return raw is null ? [] : Encoding.Unicode.GetString(raw).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    internal static bool Locate(string instanceId, out uint dev)
    {
        dev = 0;
        return !string.IsNullOrEmpty(instanceId) && OperatingSystem.IsWindows() && Native.CM_Locate_DevNodeW(out dev, instanceId, 0) == 0;
    }

    /// <summary>The parent node and its instance ID; false at the top.</summary>
    internal static bool Parent(uint dev, out uint parent, out string parentId)
    {
        parentId = string.Empty;
        if (Native.CM_Get_Parent(out parent, dev, 0) != 0) return false;
        var buf = new char[Native.MaxDeviceIdLen + 1];
        if (Native.CM_Get_Device_IDW(parent, buf, buf.Length, 0) != 0) return false;
        parentId = new string(buf).TrimEnd('\0');
        return parentId.Length > 0;
    }

    /// <summary>DEVPKEY_Device_Service: the driver service, e.g. "USBHUB3" for a hub.</summary>
    internal static string? Service(uint dev) => String(dev, Key(DeviceBase, 6));

    /// <summary>DEVPKEY_Device_Address: for a USB device, the number of its port on the hub.</summary>
    internal static uint? Address(uint dev)
    {
        var raw = Raw(dev, Key(DeviceBase, 30), Native.DevPropTypeUInt32);
        return raw is { Length: 4 } ? BitConverter.ToUInt32(raw) : null;
    }

    private static string? String(uint dev, Native.PropKey key)
    {
        var raw = Raw(dev, key, DevPropTypeString);
        return raw is null ? null : Encoding.Unicode.GetString(raw).TrimEnd('\0').Trim();
    }

    private const uint DevPropTypeString = Native.DevPropTypeString;

    private static byte[]? Raw(uint dev, Native.PropKey key, uint wantType)
    {
        uint size = 0;
        int cr = Native.CM_Get_DevNode_PropertyW(dev, ref key, out _, null, ref size, 0);
        if (cr != Native.CrBufferSmall || size is 0 or > 65536) return null;
        var buf = new byte[size];
        if (Native.CM_Get_DevNode_PropertyW(dev, ref key, out uint type, buf, ref size, 0) != 0 || type != wantType) return null;
        return buf.AsSpan(0, (int)size).ToArray();
    }

    internal static class Native
    {
        public const int MaxDeviceIdLen = 200;
        public const uint DevPropTypeUInt32 = 0x07;
        public const uint DevPropTypeStringList = 0x2012;
        public const uint DevPropTypeGuid = 0x0D;

        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int CM_Get_Parent(out uint parent, uint devInst, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int CM_Get_Device_IDW(uint devInst, [Out] char[] buffer, int length, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int CM_Get_Device_Interface_List_SizeW(out uint length, ref Guid interfaceClass, string deviceId, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int CM_Get_Device_Interface_ListW(ref Guid interfaceClass, string deviceId, [Out] char[] buffer, uint length, uint flags);

        public const int CrBufferSmall = 0x1A;
        public const uint DevPropTypeString = 0x12;

        [StructLayout(LayoutKind.Sequential)]
        internal struct PropKey
        {
            public Guid fmtid;
            public uint pid;
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int CM_Get_DevNode_PropertyW(uint devInst, ref PropKey key, out uint type, byte[]? buffer, ref uint size, uint flags);
    }
}
