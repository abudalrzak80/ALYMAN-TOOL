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

    internal static class Native
    {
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
