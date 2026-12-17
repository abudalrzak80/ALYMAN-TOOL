using System.Runtime.InteropServices;
using Alyman.Core.Phone;

namespace Alyman.Windows;

/// <summary>
/// Reads what a phone's MTP part says about itself through Windows Portable Devices, the API File Explorer uses:
/// maker, model, Android version, serial, name, battery and each storage's size and free space. Read-only: nothing is
/// opened for writing and no file is touched. Null when the phone is not in file-transfer mode or does not answer.
/// </summary>
public static class MtpInfoReader
{
    // GUID_DEVINTERFACE_WPD
    private static Guid _wpdInterface = new("6ac27878-a6fa-4155-ba85-f98f491d4f33");

    private static readonly Guid WpdDevice = new("26d4979a-e643-4626-9e2b-736dc0c92fdc");       // WPD_DEVICE_PROPERTIES_V1
    private static readonly Guid FunctionalProps = new("8f052d93-abca-4fc5-a5ac-b01df4dbe598"); // WPD_FUNCTIONAL_OBJECT_PROPERTIES_V1
    private static readonly Guid StorageProps = new("01a3057a-74d6-4e80-bea7-dc4c212ce50a");    // WPD_STORAGE_OBJECT_PROPERTIES_V1
    private static readonly Guid ObjectProps = new("ef6b490d-5cd8-437a-affc-da8b60ee4a3c");     // WPD_OBJECT_PROPERTIES_V1
    private static readonly Guid ClientProps = new("204d9f0c-2292-4080-9f42-40664e70f859");     // WPD_CLIENT_INFORMATION_PROPERTIES_V1
    private static readonly Guid FunctionalCategoryStorage = new("23f05bbc-15de-4c2a-a55b-a9af5ce412ef");

    private static PropertyKey K(Guid g, uint pid) => new() { fmtid = g, pid = pid };

    /// <summary>The WPD path of a device instance (its "…&amp;MI_00" MTP part); null when it has none.</summary>
    public static string? WpdPath(string instanceId)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (DeviceProps.Native.CM_Get_Device_Interface_List_SizeW(out uint len, ref _wpdInterface, instanceId, 0) != 0 || len <= 1 || len > 32768) return null;
        var buf = new char[len];
        if (DeviceProps.Native.CM_Get_Device_Interface_ListW(ref _wpdInterface, instanceId, buf, len, 0) != 0) return null;
        string first = new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        return first.Length > 0 ? first : null;
    }

    public static MtpInfo? Read(string wpdPath)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(wpdPath)) return null;
        IPortableDevice? device = null;
        try
        {
            device = (IPortableDevice)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("f7c0039a-4762-488a-b4b3-760ef9a1ba9b"))!)!;   // PortableDeviceFTM
            var client = (IPortableDeviceValues)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("0c15d503-d017-47ce-9016-7b3f978721cc"))!)!;   // PortableDeviceValues
            var name = K(ClientProps, 2); client.SetStringValue(ref name, "ALYMAN TOOL");
            var major = K(ClientProps, 3); client.SetUnsignedIntegerValue(ref major, 11);
            var access = K(ClientProps, 9); client.SetUnsignedIntegerValue(ref access, 0x80000000);   // GENERIC_READ: never opened for writing
            device.Open(wpdPath, client);
            device.Content(out var content);
            content.Properties(out var props);

            props.GetValues("DEVICE", null, out var v);
            string S(uint pid) { var k = K(WpdDevice, pid); try { v.GetStringValue(ref k, out var s); return s ?? string.Empty; } catch (COMException) { return string.Empty; } }
            int? battery = null;
            try { var k = K(WpdDevice, 4); v.GetUnsignedIntegerValue(ref k, out uint b); battery = (int)Math.Min(b, 100u); } catch (COMException) { }

            var storages = new List<MtpStorage>();
            content.EnumObjects(0, "DEVICE", null, out var children);
            for (int i = 0; i < 16; i++)
            {
                children.Next(1, out string? id, out uint got);
                if (got == 0 || string.IsNullOrEmpty(id)) break;
                try
                {
                    props.GetValues(id, null, out var o);
                    var cat = K(FunctionalProps, 2);    // WPD_FUNCTIONAL_OBJECT_CATEGORY
                    o.GetGuidValue(ref cat, out Guid category);
                    if (category != FunctionalCategoryStorage) continue;
                    var cap = K(StorageProps, 4); o.GetUnsignedLargeIntegerValue(ref cap, out ulong capacity);
                    var free = K(StorageProps, 5); o.GetUnsignedLargeIntegerValue(ref free, out ulong freeBytes);
                    string label = string.Empty;
                    try { var n = K(ObjectProps, 4); o.GetStringValue(ref n, out label); } catch (COMException) { }
                    storages.Add(new MtpStorage(label ?? string.Empty, capacity, freeBytes));
                }
                catch (COMException) { }
            }
            return new MtpInfo(S(7), S(8), S(3), S(9), S(12), battery, storages);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException or UnauthorizedAccessException)
        {
            AppLog.Warn("MTP: " + e.Message);
            return null;
        }
        finally
        {
            try { device?.Close(); } catch (COMException) { }
        }
    }

    // ---------- Windows Portable Devices interfaces (PortableDeviceApi.h), only up to the last method used ----------

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey
    {
        public Guid fmtid;
        public uint pid;
    }

    [ComImport, Guid("625e2df8-6392-4cf0-9ad1-3cfa5f17775c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDevice
    {
        void Open([MarshalAs(UnmanagedType.LPWStr)] string pnpDeviceId, IPortableDeviceValues clientInfo);
        void SendCommand(uint flags, IPortableDeviceValues parameters, out IPortableDeviceValues results);
        void Content(out IPortableDeviceContent content);
        void Capabilities(out IntPtr capabilities);
        void Cancel();
        void Close();
    }

    [ComImport, Guid("6a96ed84-7c73-4480-9938-bf5af477d426"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDeviceContent
    {
        void EnumObjects(uint flags, [MarshalAs(UnmanagedType.LPWStr)] string parentObjectId, IPortableDeviceValues? filter, out IEnumPortableDeviceObjectIDs objects);
        void Properties(out IPortableDeviceProperties properties);
    }

    [ComImport, Guid("7f6d695c-03df-4439-a809-59266beee3a6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDeviceProperties
    {
        void GetSupportedProperties([MarshalAs(UnmanagedType.LPWStr)] string objectId, out IntPtr keys);
        void GetPropertyAttributes([MarshalAs(UnmanagedType.LPWStr)] string objectId, ref PropertyKey key, out IPortableDeviceValues attributes);
        void GetValues([MarshalAs(UnmanagedType.LPWStr)] string objectId, [MarshalAs(UnmanagedType.Interface)] object? keys, out IPortableDeviceValues values);
    }

    [ComImport, Guid("10ece955-cf41-4728-bfa0-41eedf1bbf19"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IEnumPortableDeviceObjectIDs
    {
        // always asked for one at a time: the LPWSTR* then points at a single string
        void Next(uint count, [MarshalAs(UnmanagedType.LPWStr)] out string? objectId, out uint fetched);
    }

    [ComImport, Guid("6848f6f2-3155-4f86-b6f5-263eeeab3143"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDeviceValues
    {
        void GetCount(out uint count);
        void GetAt(uint index, ref PropertyKey key, IntPtr value);
        void SetValue(ref PropertyKey key, IntPtr value);
        void GetValue(ref PropertyKey key, IntPtr value);
        void SetStringValue(ref PropertyKey key, [MarshalAs(UnmanagedType.LPWStr)] string value);
        void GetStringValue(ref PropertyKey key, [MarshalAs(UnmanagedType.LPWStr)] out string value);
        void SetUnsignedIntegerValue(ref PropertyKey key, uint value);
        void GetUnsignedIntegerValue(ref PropertyKey key, out uint value);
        void SetSignedIntegerValue(ref PropertyKey key, int value);
        void GetSignedIntegerValue(ref PropertyKey key, out int value);
        void SetUnsignedLargeIntegerValue(ref PropertyKey key, ulong value);
        void GetUnsignedLargeIntegerValue(ref PropertyKey key, out ulong value);
        void SetSignedLargeIntegerValue(ref PropertyKey key, long value);
        void GetSignedLargeIntegerValue(ref PropertyKey key, out long value);
        void SetFloatValue(ref PropertyKey key, float value);
        void GetFloatValue(ref PropertyKey key, out float value);
        void SetErrorValue(ref PropertyKey key, int value);
        void GetErrorValue(ref PropertyKey key, out int value);
        void SetKeyValue(ref PropertyKey key, ref PropertyKey value);
        void GetKeyValue(ref PropertyKey key, out PropertyKey value);
        void SetBoolValue(ref PropertyKey key, int value);
        void GetBoolValue(ref PropertyKey key, out int value);
        void SetIUnknownValue(ref PropertyKey key, [MarshalAs(UnmanagedType.IUnknown)] object value);
        void GetIUnknownValue(ref PropertyKey key, [MarshalAs(UnmanagedType.IUnknown)] out object value);
        void SetGuidValue(ref PropertyKey key, ref Guid value);
        void GetGuidValue(ref PropertyKey key, out Guid value);
    }
}
