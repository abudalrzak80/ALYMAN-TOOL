using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Alyman.Core.Drivers;

namespace Alyman.Windows;

/// <summary>
/// Binds a trusted, signed driver that is already on Windows to an interface whose hardware ID it does not
/// list: what a technician does with Device Manager → "Have Disk", in one click. MTP → Windows' own MTP INF;
/// COM/VCOM → Windows' usbser.inf (MTK-type preloaders of any brand are plain CDC serial); ADB/Fastboot →
/// the ADB driver installed on this PC. Needs administrator.
/// </summary>
public static class DriverBind
{
    private static readonly string[] MtpInfNames = ["wpdmtphw.inf", "wpdmtp.inf"];

    private static string InfDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF");

    /// <summary>Windows' own MTP INF files (the name changed between Windows versions).</summary>
    public static IReadOnlyList<string> MtpInfs()
    {
        var hits = new List<string>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(InfDir, "wpd*.inf"))
            {
                try { if (File.ReadAllText(f).Contains("MTP USB Device", StringComparison.OrdinalIgnoreCase)) hits.Add(f); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (hits.Count == 0)
            hits.AddRange(MtpInfNames.Select(n => Path.Combine(InfDir, n)).Where(File.Exists));
        return hits;
    }

    /// <summary>The INF to use for a kind, or null when this PC has none.</summary>
    public static string? InfFor(BindKind kind)
    {
        switch (kind)
        {
            case BindKind.Mtp:
                var mtp = MtpInfs();
                return mtp.Count > 0 ? mtp[0] : null;
            case BindKind.Serial:
                string usbser = Path.Combine(InfDir, "usbser.inf");
                return File.Exists(usbser) ? usbser : null;
            case BindKind.Adb:
            case BindKind.Fastboot:
                try
                {
                    foreach (var f in Directory.EnumerateFiles(InfDir, "oem*.inf"))
                    {
                        try { if (Mtp.IsAdbInf(File.ReadAllText(f))) return f; }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                return null;
            default: return null;
        }
    }

    /// <summary>Binds the INF's driver whose description matches. Returns null on success, otherwise why not.</summary>
    public static string? Bind(string instanceId, string inf, Regex description)
    {
        ArgumentNullException.ThrowIfNull(description);
        IntPtr set = Native.SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        if (set == Native.Invalid) return "list " + Marshal.GetLastPInvokeError();
        try
        {
            var d = new Native.DevInfo { CbSize = Marshal.SizeOf<Native.DevInfo>() };
            if (!Native.SetupDiOpenDeviceInfoW(set, instanceId, IntPtr.Zero, 0, ref d)) return "الجهاز غير موجود (" + Marshal.GetLastPInvokeError() + ")";
            var p = new Native.InstallParams { CbSize = Marshal.SizeOf<Native.InstallParams>() };
            if (!Native.SetupDiGetDeviceInstallParamsW(set, ref d, ref p)) return "params " + Marshal.GetLastPInvokeError();
            p.DriverPath = inf;
            p.Flags |= Native.DiEnumSingleInf;
            p.FlagsEx |= Native.DiFlagsExAllowExcludedDrvs;
            if (!Native.SetupDiSetDeviceInstallParamsW(set, ref d, ref p)) return "setparams " + Marshal.GetLastPInvokeError();
            if (!Native.SetupDiBuildDriverInfoList(set, ref d, Native.SpditClassDriver)) return "build " + Marshal.GetLastPInvokeError();

            var chosen = default(Native.DrvInfo);
            bool found = false;
            var seen = new List<string>();
            for (int i = 0; i < 400; i++)
            {
                var x = new Native.DrvInfo { CbSize = Marshal.SizeOf<Native.DrvInfo>() };
                if (!Native.SetupDiEnumDriverInfoW(set, ref d, Native.SpditClassDriver, i, ref x)) break;
                seen.Add(x.Description);
                if (description.IsMatch(x.Description)) { chosen = x; found = true; break; }
            }
            if (!found) return "ما في تعريف مناسب داخل الملف (" + string.Join("; ", seen.Take(6)) + ")";
            if (!Native.SetupDiSetSelectedDriverW(set, ref d, ref chosen)) return "select " + Marshal.GetLastPInvokeError();
            if (!Native.DiInstallDevice(IntPtr.Zero, set, ref d, ref chosen, 0, out _)) return "ويندوز رفض التثبيت (" + Marshal.GetLastPInvokeError() + ")";
            return null;
        }
        finally { Native.SetupDiDestroyDeviceInfoList(set); }
    }

    /// <summary>Forces Windows' own MTP driver onto a device by one of its hardware IDs.</summary>
    public static bool ForceMtp(string hardwareId, string inf) =>
        Native.UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, hardwareId, inf, Native.InstallFlagForce, out _);

    internal static class Native
    {
        public static readonly IntPtr Invalid = new(-1);
        public const int DiEnumSingleInf = 0x00010000;
        public const int DiFlagsExAllowExcludedDrvs = 0x00000800;
        public const int SpditClassDriver = 1;
        public const uint InstallFlagForce = 1;

        [StructLayout(LayoutKind.Sequential)]
        public struct DevInfo
        {
            public int CbSize;
            public Guid ClassGuid;
            public int DevInst;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct InstallParams
        {
            public int CbSize;
            public int Flags;
            public int FlagsEx;
            public IntPtr HwndParent;
            public IntPtr InstallMsgHandler;
            public IntPtr InstallMsgHandlerContext;
            public IntPtr FileQueue;
            public UIntPtr ClassInstallReserved;
            public int Reserved;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DriverPath;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct DrvInfo
        {
            public int CbSize;
            public int DriverType;
            public UIntPtr Reserved;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string MfgName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string ProviderName;
            public long DriverDate;
            public ulong DriverVersion;
        }

#pragma warning disable SYSLIB1054 // these structs hold fixed-size strings, which LibraryImport cannot marshal
        [DllImport("setupapi.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr classGuid, IntPtr hwnd);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiOpenDeviceInfoW(IntPtr set, string instanceId, IntPtr hwnd, int flags, ref DevInfo d);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiGetDeviceInstallParamsW(IntPtr set, ref DevInfo d, ref InstallParams p);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiSetDeviceInstallParamsW(IntPtr set, ref DevInfo d, ref InstallParams p);

        [DllImport("setupapi.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiBuildDriverInfoList(IntPtr set, ref DevInfo d, int type);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiEnumDriverInfoW(IntPtr set, ref DevInfo d, int type, int index, ref DrvInfo info);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiSetSelectedDriverW(IntPtr set, ref DevInfo d, ref DrvInfo info);

        [DllImport("setupapi.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("newdev.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DiInstallDevice(IntPtr hwnd, IntPtr set, ref DevInfo d, ref DrvInfo info, int flags, [MarshalAs(UnmanagedType.Bool)] out bool reboot);

        [DllImport("newdev.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UpdateDriverForPlugAndPlayDevicesW(IntPtr hwnd, string hardwareId, string fullInfPath, uint flags, [MarshalAs(UnmanagedType.Bool)] out bool reboot);
#pragma warning restore SYSLIB1054
    }
}
