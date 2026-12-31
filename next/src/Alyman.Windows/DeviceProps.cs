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

    /// <summary>A present device as Device Manager shows it: its name and its problem code (0 = working).</summary>
    public readonly record struct NameAndCode(string Name, int Code);

    /// <summary>
    /// The instance IDs of every device that is plugged in now, in one call to the Plug and Play manager. A few
    /// milliseconds, against the hundred and more that WMI (Win32_PnPEntity) spends reading every property of every
    /// device each time it is asked: this is what the live list runs on.
    /// </summary>
    public static IReadOnlyList<string> PresentIds() => Ids(Native.IdListPresent);

    /// <summary>The devices Windows remembers that are not plugged in now, with their class (a phone that was here once).</summary>
    public static IReadOnlyList<Alyman.Core.Drivers.GhostDevice> Remembered()
    {
        var here = PresentIds();
        if (here.Count == 0) return [];                                  // not even the PC itself: the list could not be read
        var present = here.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Ids(0).Where(id => !present.Contains(id))
            .Select(id => new Alyman.Core.Drivers.GhostDevice(id, Native.CM_Locate_DevNodeW(out uint dev, id, Native.LocatePhantom) == 0 ? ClassGuid(dev) : string.Empty)).ToList();
    }

    private static string[] Ids(uint which)
    {
        if (!OperatingSystem.IsWindows()) return [];
        // the list can grow between the two calls (a phone plugged in right now): asked again with the new size
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (Native.CM_Get_Device_ID_List_SizeW(out uint length, null, which) != 0 || length <= 1) return [];
            var buf = new char[length + 512];
            int cr = Native.CM_Get_Device_ID_ListW(null, buf, (uint)buf.Length, which);
            if (cr == 0) return new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (cr != Native.CrBufferSmall) return [];
        }
        return [];
    }

    /// <summary>The device's shown name (friendly name, else its description) and problem code; null when it just left.</summary>
    public static NameAndCode? Look(string instanceId)
    {
        if (!Locate(instanceId, out uint dev) || Native.CM_Get_DevNode_Status(out uint status, out uint problem, dev, 0) != 0) return null;
        string name = String(dev, Key(DeviceBase, 14)) is { Length: > 0 } friendly ? friendly : String(dev, Key(DeviceBase, 2)) ?? string.Empty;
        return new NameAndCode(name, (status & Native.DnHasProblem) != 0 ? (int)problem : 0);
    }

    /// <summary>The device's compatible IDs (DEVPKEY_Device_CompatibleIds). Empty when not present.</summary>
    public static IReadOnlyList<string> CompatibleIds(string instanceId) => Locate(instanceId, out uint dev) ? Strings(dev, Key(DeviceBase, 4)) : [];

    /// <summary>A present device with its IDs, its problem code and the driver it has now; null when it just left.</summary>
    public static Alyman.Core.Pc.PcPart? Part(string instanceId)
    {
        if (!Locate(instanceId, out uint dev) || Native.CM_Get_DevNode_Status(out uint status, out uint problem, dev, 0) != 0) return null;
        string name = String(dev, Key(DeviceBase, 14)) is { Length: > 0 } friendly ? friendly : String(dev, Key(DeviceBase, 2)) ?? string.Empty;
        DateTime? date = null;
        if (Raw(dev, Key(DriverProps, 2), Native.DevPropTypeFileTime) is { Length: 8 } raw && BitConverter.ToInt64(raw) is > 0 and < 2650467743990000000 and var ticks)
            date = DateTime.FromFileTimeUtc(ticks).Date;
        return new Alyman.Core.Pc.PcPart(instanceId, name,
            String(dev, Key(DeviceBase, 9)) ?? string.Empty, ClassGuid(dev),
            [.. Strings(dev, Key(DeviceBase, 3)), .. Strings(dev, Key(DeviceBase, 4))],
            (status & Native.DnHasProblem) != 0 ? (int)problem : 0,
            String(dev, Key(DriverProps, 5)) ?? string.Empty,
            String(dev, Key(DriverProps, 9)) ?? string.Empty,
            String(dev, Key(DriverProps, 3)) ?? string.Empty,
            date,
            String(dev, Key(DriverProps, 8)) ?? string.Empty);
    }

    private static string[] Strings(uint dev, Native.PropKey key)
    {
        var raw = Raw(dev, key, Native.DevPropTypeStringList);
        return raw is null ? [] : Encoding.Unicode.GetString(raw).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>The device's driver service (DEVPKEY_Device_Service), e.g. "qcusbser"; empty when none or not present.</summary>
    public static string Service(string instanceId) => Locate(instanceId, out uint dev) ? String(dev, Key(DeviceBase, 6)) ?? string.Empty : string.Empty;

    /// <summary>The file of a driver service ("qcusbser.sys"), from its ImagePath; empty when not known.</summary>
    public static string ServiceFile(string service)
    {
        if (string.IsNullOrWhiteSpace(service) || service.IndexOfAny(['\\', '/']) >= 0) return string.Empty;
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + service);
            return k?.GetValue("ImagePath", null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames) is string p ? Path.GetFileName(p.Trim('"')) : string.Empty;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException) { return string.Empty; }
    }

    private static readonly Guid ContainerProps = new("656a3bb3-ecc0-43fd-8477-4ae0404a96cd");

    /// <summary>
    /// What Windows keeps for the device's container, as "Devices and Printers" shows it: model number (SM-S928B),
    /// model name, maker. Windows fills these from MTP when the phone was in file-transfer mode. Empty strings when unknown.
    /// </summary>
    public static (string Number, string Name, string Maker) ContainerModel(string instanceId)
    {
        if (!Locate(instanceId, out uint dev)) return (string.Empty, string.Empty, string.Empty);
        string devModel = String(dev, Key(new Guid("78c34fc8-104a-4aca-9ea4-524d52996e57"), 39)) ?? string.Empty;   // DEVPKEY_Device_Model
        var raw = Raw(dev, Key(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2), Native.DevPropTypeGuid);   // DEVPKEY_Device_ContainerId
        if (raw is not { Length: 16 }) return (string.Empty, devModel, string.Empty);
        var container = new Guid(raw);
        if (container == new Guid("00000000-0000-0000-ffff-ffffffffffff")) return (string.Empty, devModel, string.Empty);   // the PC's own
        var keys = new[]
        {
            new Native.PropCompKey { Key = Key(ContainerProps, 8195) },   // DEVPKEY_DeviceContainer_ModelNumber
            new Native.PropCompKey { Key = Key(ContainerProps, 8194) },   // DEVPKEY_DeviceContainer_ModelName
            new Native.PropCompKey { Key = Key(ContainerProps, 8192) },   // DEVPKEY_DeviceContainer_Manufacturer
        };
        var got = new string[3];
        IntPtr props = IntPtr.Zero;
        uint count = 0;
        try
        {
            if (Native.DevGetObjectProperties(Native.DevObjectTypeDeviceContainer, container.ToString("B"), 0, (uint)keys.Length, keys, out count, out props) != 0 || props == IntPtr.Zero)
                return (string.Empty, devModel, string.Empty);
            int size = Marshal.SizeOf<Native.DevProperty>();
            for (int i = 0; i < count; i++)
            {
                var p = Marshal.PtrToStructure<Native.DevProperty>(props + i * size);
                if (p.Type != Native.DevPropTypeString || p.Buffer == IntPtr.Zero || p.BufferSize is 0 or > 1024) continue;
                string v = (Marshal.PtrToStringUni(p.Buffer, (int)p.BufferSize / 2) ?? string.Empty).TrimEnd('\0').Trim();
                for (int k = 0; k < keys.Length; k++)
                    if (p.CompKey.Key.fmtid == keys[k].Key.fmtid && p.CompKey.Key.pid == keys[k].Key.pid) got[k] = v;
            }
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException) { }   // older Windows: only the devnode's own model
        finally { if (props != IntPtr.Zero) Native.DevFreeObjectProperties(count, props); }
        return (got[0] ?? string.Empty, (got[1] ?? string.Empty).Length > 0 ? got[1]! : devModel, got[2] ?? string.Empty);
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
        return Locate(instanceId, out uint dev) ? Strings(dev, Key(DeviceBase, 3)) : [];
    }

    /// <summary>
    /// Has Windows look again at the hub port (or composite parent) the device hangs on, and retry a failed driver
    /// install there. Never the whole PC: «Scan for hardware changes» (pnputil /scan-devices) re-detects every
    /// device, and on a busy PC the mouse and keyboard freeze for seconds while it runs.
    /// </summary>
    public static bool Reenumerate(string nodeId) =>
        IsLocalParent(nodeId) && Locate(nodeId, out uint dev) && Native.CM_Reenumerate_DevNode(dev, Native.ReenumerateRetryInstallation) == 0;

    /// <summary>The node a device hangs on (its hub, or the phone's composite node for an interface); null when not present.</summary>
    public static string? ParentId(string instanceId) =>
        Locate(instanceId, out uint dev) && Parent(dev, out _, out string parentId) && IsLocalParent(parentId) ? parentId : null;

    /// <summary>Not the top of the tree: re-detecting that would be the whole-PC rescan again.</summary>
    private static bool IsLocalParent(string? id) => !string.IsNullOrEmpty(id)
        && !id.StartsWith(@"HTREE\", StringComparison.OrdinalIgnoreCase) && !id.StartsWith(@"ROOT\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Waits (at most <paramref name="max"/>) until Windows has no driver install in progress. True when none is left.</summary>
    public static bool WaitInstalls(TimeSpan max) =>
        OperatingSystem.IsWindows() && Native.CMP_WaitNoPendingInstallEvents((uint)Math.Clamp(max.TotalMilliseconds, 0, 120_000)) == 0;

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
        public const uint DevPropTypeFileTime = 0x10;
        public const int DevObjectTypeDeviceContainer = 2;

        [StructLayout(LayoutKind.Sequential)]
        internal struct PropCompKey
        {
            public PropKey Key;
            public int Store;          // DEVPROP_STORE_SYSTEM
            public IntPtr LocaleName;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct DevProperty
        {
            public PropCompKey CompKey;
            public uint Type;
            public uint BufferSize;
            public IntPtr Buffer;
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int DevGetObjectProperties(int objectType, string objectId, uint queryFlags, uint requestedCount,
            [In] PropCompKey[] requested, out uint count, out IntPtr properties);

        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern void DevFreeObjectProperties(uint count, IntPtr properties);

        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int CM_Get_Parent(out uint parent, uint devInst, uint flags);

        /// <summary>CM_GETIDLIST_FILTER_PRESENT: only devices that are plugged in now.</summary>
        public const uint IdListPresent = 0x100;

        /// <summary>CM_LOCATE_DEVNODE_PHANTOM: also a device that is not plugged in.</summary>
        public const uint LocatePhantom = 1;

        /// <summary>DN_HAS_PROBLEM: the problem number is valid (Device Manager's yellow mark).</summary>
        public const uint DnHasProblem = 0x400;

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int CM_Get_Device_ID_List_SizeW(out uint length, string? filter, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int CM_Get_Device_ID_ListW(string? filter, [Out] char[] buffer, uint length, uint flags);

        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);

        /// <summary>CM_REENUMERATE_RETRY_INSTALLATION: asynchronous, and a device whose install failed is tried again.</summary>
        public const uint ReenumerateRetryInstallation = 0x2;

        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int CM_Reenumerate_DevNode(uint devInst, uint flags);

        /// <summary>WAIT_OBJECT_0 (0) once no device install is pending; WAIT_TIMEOUT (0x102) otherwise.</summary>
        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern uint CMP_WaitNoPendingInstallEvents(uint timeoutMs);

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
