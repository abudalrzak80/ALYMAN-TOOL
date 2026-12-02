
# ------------------------------------------------------------------
#  FORCE-BIND ("Have Disk"): attach a trusted, signed driver that already
#  exists on Windows to an interface whose hardware ID it does not list.
#  Exactly what a technician does in Device Manager -> Have Disk, but in
#  one click:  MTP -> Windows' own wpdmtp.inf · ADB -> the installed ADB
#  driver · COM/VCOM -> Windows' own usbser.inf (MTK-type preloaders of any
#  brand are plain CDC serial).
# ------------------------------------------------------------------
if (-not ('AlymanBind' -as [type])) {
    try {
        Add-Type -ErrorAction Stop -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class AlymanBind {
    [StructLayout(LayoutKind.Sequential)] public struct DEVINFO { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct INSTPARAMS {
        public int cbSize; public int Flags; public int FlagsEx; public IntPtr hwndParent; public IntPtr InstallMsgHandler; public IntPtr InstallMsgHandlerContext;
        public IntPtr FileQueue; public UIntPtr ClassInstallReserved; public int Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DriverPath; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct DRVINFO {
        public int cbSize; public int DriverType; public UIntPtr Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string MfgName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string ProviderName;
        public long DriverDate; public ulong DriverVersion; }
    [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr cls, IntPtr hwnd);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiOpenDeviceInfoW(IntPtr set, string id, IntPtr hwnd, int flags, ref DEVINFO d);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInstallParamsW(IntPtr set, ref DEVINFO d, ref INSTPARAMS p);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiSetDeviceInstallParamsW(IntPtr set, ref DEVINFO d, ref INSTPARAMS p);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiBuildDriverInfoList(IntPtr set, ref DEVINFO d, int type);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiEnumDriverInfoW(IntPtr set, ref DEVINFO d, int type, int i, ref DRVINFO di);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiSetSelectedDriverW(IntPtr set, ref DEVINFO d, ref DRVINFO di);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("newdev.dll", SetLastError = true)] static extern bool DiInstallDevice(IntPtr hwnd, IntPtr set, ref DEVINFO d, ref DRVINFO di, int flags, out bool reboot);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr set, ref DEVINFO d, int prop, byte[] buf, int size);
    public static string SetFriendly(string instanceId, string name) {
        IntPtr set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        if (set == new IntPtr(-1)) return "list";
        try {
            DEVINFO d = new DEVINFO(); d.cbSize = Marshal.SizeOf(typeof(DEVINFO));
            if (!SetupDiOpenDeviceInfoW(set, instanceId, IntPtr.Zero, 0, ref d)) return "open " + Marshal.GetLastWin32Error();
            byte[] b = System.Text.Encoding.Unicode.GetBytes(name + "\0");
            if (!SetupDiSetDeviceRegistryPropertyW(set, ref d, 0x0C, b, b.Length)) return "set " + Marshal.GetLastWin32Error();   // SPDRP_FRIENDLYNAME
            return "";
        } finally { SetupDiDestroyDeviceInfoList(set); }
    }
    // returns "" on success, otherwise the reason
    public static string Bind(string instanceId, string inf, string descRegex) {
        IntPtr set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        if (set == new IntPtr(-1)) return "list " + Marshal.GetLastWin32Error();
        try {
            DEVINFO d = new DEVINFO(); d.cbSize = Marshal.SizeOf(typeof(DEVINFO));
            if (!SetupDiOpenDeviceInfoW(set, instanceId, IntPtr.Zero, 0, ref d)) return "open " + Marshal.GetLastWin32Error();
            INSTPARAMS p = new INSTPARAMS(); p.cbSize = Marshal.SizeOf(typeof(INSTPARAMS));
            if (!SetupDiGetDeviceInstallParamsW(set, ref d, ref p)) return "params " + Marshal.GetLastWin32Error();
            p.DriverPath = inf; p.Flags |= 0x00010000; p.FlagsEx |= 0x00000800;   // DI_ENUMSINGLEINF, DI_FLAGSEX_ALLOWEXCLUDEDDRVS
            if (!SetupDiSetDeviceInstallParamsW(set, ref d, ref p)) return "setparams " + Marshal.GetLastWin32Error();
            if (!SetupDiBuildDriverInfoList(set, ref d, 1)) return "build " + Marshal.GetLastWin32Error();   // SPDIT_CLASSDRIVER
            var rx = new System.Text.RegularExpressions.Regex(descRegex, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            DRVINFO di = new DRVINFO(); di.cbSize = Marshal.SizeOf(typeof(DRVINFO));
            bool got = false; string seen = "";
            for (int i = 0; i < 400; i++) {
                DRVINFO x = new DRVINFO(); x.cbSize = di.cbSize;
                if (!SetupDiEnumDriverInfoW(set, ref d, 1, i, ref x)) break;
                seen += x.Description + "; ";
                if (rx.IsMatch(x.Description)) { di = x; got = true; break; }
            }
            if (!got) return "no match in INF (" + seen + ")";
            if (!SetupDiSetSelectedDriverW(set, ref d, ref di)) return "select " + Marshal.GetLastWin32Error();
            bool rb;
            if (!DiInstallDevice(IntPtr.Zero, set, ref d, ref di, 0, out rb)) return "install " + Marshal.GetLastWin32Error();
            return "";
        } finally { SetupDiDestroyDeviceInfoList(set); }
    }
}
'@
    } catch { }
}
# which trusted driver fits which interface
function Bind-Pick([string]$kind, [string]$proto = '') {
    switch ($kind) {
        'mtp'    { $i = @(Find-MtpInf); return @{ inf = $(if ($i.Count) { $i[0] } else { '' }); rx = 'MTP' ; label = 'MTP (نقل الملفات) — تعريف ويندوز' } }
        'serial' { return @{ inf = (Join-Path $env:SystemRoot 'INF\usbser.inf'); rx = 'Serial'; label = 'منفذ COM (VCOM / Preloader / META) — تعريف ويندوز' } }
        'adb'    {
            $hit = ''
            foreach ($f in @(Get-ChildItem -LiteralPath (Join-Path $env:SystemRoot 'INF') -Filter 'oem*.inf' -File -ErrorAction SilentlyContinue)) {
                try { $t = Get-Content -LiteralPath $f.FullName -Raw -ErrorAction Stop } catch { continue }
                if ($t -match '(?i)Composite ADB Interface' -and $t -match '(?i)Bootloader Interface' -and $t -match '(?i)AndroidUsbDeviceClass|WinUSB') { $hit = $f.FullName; break }
            }
            if ($proto -eq 'fastboot') { return @{ inf = $hit; rx = 'Bootloader Interface'; label = 'Fastboot — التعريف المثبّت' } }
            return @{ inf = $hit; rx = 'Composite ADB Interface|ADB Interface'; label = 'ADB — التعريف المثبّت' }
        }
    }
    return $null
}
# what an unknown interface most likely is, from its compatible IDs and name
function Bind-Guess($dev) {
    $all = (@($dev.HardwareID) + @($dev.CompatibleID) + @("$($dev.Name)")) -join ' '
    if ($all -match '(?i)MTP|MS_COMP_MTP|Class_06&SubClass_01') { return 'mtp' }
    if ($all -match '(?i)SubClass_42&Prot_0[13]') { return 'adb' }
    if ($all -match '(?i)Class_02|Class_0A|VCOM|Preloader|META|\bCOM\b') { return 'serial' }
    return ''
}
function Bind-One([string]$id, [string]$kind) {
    $proto = ''
    try { $dv0 = Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.DeviceID -eq $id } | Select-Object -First 1; if ((@($dv0.CompatibleID) + @($dv0.HardwareID)) -join ' ' -match '(?i)SubClass_42&Prot_03') { $proto = 'fastboot' } } catch { }
    $pk = Bind-Pick $kind $proto
    if (-not $pk -or -not $pk.inf -or -not (Test-Path -LiteralPath $pk.inf)) { WARN ('  ما لقيت تعريف ' + $kind + ' على الويندوز' + $(if ($kind -eq 'adb') { ' — ركّب «ADB / Fastboot» من تعاريف الأوضاع أول' } else { '' })); return $false }
    if (-not ('AlymanBind' -as [type])) { WARN '  أداة الربط ما تحمّلت على هالويندوز'; return $false }
    Prog ('ربط ' + $pk.label)
    $r = [AlymanBind]::Bind($id, $pk.inf, $pk.rx)
    Prog ''
    if ($r) { WARN ('  ويندوز رفض الربط: ' + $r); return $false }
    Start-Sleep -Seconds 2
    if ((Heal-State $id) -eq 'ok') { OK ('  ✔ انربط: ' + $pk.label); [void](Phone-Name $id); return $true }
    WARN ('  انربط بس الجهاز لسا ' + (Heal-State $id)); return $false
}
function T-DrvBind {
    # arg: "<mtp|adb|serial|auto>|<InstanceId>"
    $a = "$TaskArg"; $i = $a.IndexOf('|')
    if ($i -lt 1) { BAD 'طلب غير صالح'; return }
    $kind = $a.Substring(0, $i); $id = $a.Substring($i + 1)
    $dev = Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.DeviceID -eq $id } | Select-Object -First 1
    if (-not $dev) { WARN 'الجهاز انفصل — وصّله وارجع اضغط'; return }
    if ($kind -eq 'auto') { $kind = Bind-Guess $dev; if (-not $kind) { WARN 'ما قدرت أعرف نوع هالواجهة — اختار MTP أو ADB أو COM بإيدك'; return } }
    Head ('ربط تعريف موثوق: ' + $dev.Name + '   (' + $kind + ')')
    NOTE 'تعريف موقّع موجود على الويندوز، بينربط على الواجهة متل «Have Disk» بمدير الأجهزة'
    [void](Bind-One $id $kind)
    Emit 'devprob' (Get-ProblemDevices).ToArray()
}

