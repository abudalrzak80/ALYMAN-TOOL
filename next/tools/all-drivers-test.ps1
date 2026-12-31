# «عرّف كل شي», pressed once with the published exe on a real Windows: a part that has no driver gets one from Microsoft's
# library, every phone mode gets its driver, and what the page says is held against what Windows itself says.
param([Parameter(Mandatory)][string]$Exe, [string]$Shot = '')
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = $utf8
. "$PSScriptRoot/page.ps1"
$station = 'C:\al' + [Guid]::NewGuid().ToString('N').Substring(0, 6); $app = "$station\ALYMAN.exe"; $null = New-Item -ItemType Directory $station
Copy-Item $Exe $app
[IO.File]::WriteAllText("$station\settings.json", '{ "autoHeal": false }', $utf8)

# a part without a driver: Intel's SMBus controller, whose package is in Microsoft's library and needs no real chip to load.
# Made with Windows' own software devices, told that it needs a driver; it goes with this script
Add-Type @'
using System; using System.ComponentModel; using System.Runtime.InteropServices; using System.Text; using System.Threading;
public static class Part {
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Info { public int Size; public string Id; public IntPtr Ids; public IntPtr Compatible; public IntPtr Container; public int Flags; public string Name; public string Place; public IntPtr Security; }
  [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)] delegate void Made(IntPtr h, int result, IntPtr context, string id);
  [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, PreserveSig = true)] static extern int SwDeviceCreate(string enumerator, string parent, ref Info info, int n, IntPtr props, Made told, IntPtr context, out IntPtr h);
  [DllImport("cfgmgr32.dll")] static extern void SwDeviceClose(IntPtr h);
  static IntPtr handle; static Made keep; static string made; static int result; static readonly ManualResetEvent done = new ManualResetEvent(false);
  public static string Make(string name, string id) {
    var i = new Info(); i.Size = Marshal.SizeOf(typeof(Info)); i.Id = "part"; i.Ids = Marshal.StringToHGlobalUni(id + "\0\0"); i.Flags = 1 | 2 | 8; i.Name = name;
    keep = (h, r, c, d) => { result = r; made = d; done.Set(); };
    int e = SwDeviceCreate("ALYMANTEST", "HTREE\\ROOT\\0", ref i, 0, IntPtr.Zero, keep, IntPtr.Zero, out handle);
    if (e != 0) { Said = "not made: 0x" + e.ToString("X8"); return null; }
    if (!done.WaitOne(60000)) { Said = "Windows did not say that the part is there"; return null; }
    Said = "Windows answered 0x" + result.ToString("X8") + " for " + made;            // no driver for it can be an error here: its code is what counts
    return string.IsNullOrEmpty(made) ? "SWD\\ALYMANTEST\\part" : made;
  }
  // the other way: a part in the registry, marked as one whose driver could not be installed
  [StructLayout(LayoutKind.Sequential)] struct Data { public int Size; public Guid Class; public uint Inst; public IntPtr R; }
  [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid g, IntPtr h);
  [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiCreateDeviceInfoW(IntPtr s, string name, ref Guid g, string desc, IntPtr h, int flags, ref Data d);
  [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr s, ref Data d, int prop, byte[] b, int n);
  [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiCallClassInstaller(int f, IntPtr s, ref Data d);
  [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiGetDeviceInstanceIdW(IntPtr s, ref Data d, StringBuilder b, int n, IntPtr r);
  static void Must(bool ok, string what) { if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error(), what + ": " + Marshal.GetLastWin32Error()); }
  public static string MakeRoot(string name, string id) {
    var g = Guid.Empty; IntPtr s = SetupDiCreateDeviceInfoList(ref g, IntPtr.Zero);
    var d = new Data(); d.Size = Marshal.SizeOf(typeof(Data));
    Must(SetupDiCreateDeviceInfoW(s, "ALYMANTEST", ref g, name, IntPtr.Zero, 1, ref d), "make");
    byte[] b = Encoding.Unicode.GetBytes(id + "\0\0");
    Must(SetupDiSetDeviceRegistryPropertyW(s, ref d, 1, b, b.Length), "its id");
    Must(SetupDiSetDeviceRegistryPropertyW(s, ref d, 10, BitConverter.GetBytes(0x40), 4), "its flag");       // CONFIGFLAG_FAILEDINSTALL
    Must(SetupDiCallClassInstaller(0x19, s, ref d), "register");
    var i = new StringBuilder(256); Must(SetupDiGetDeviceInstanceIdW(s, ref d, i, 256, IntPtr.Zero), "its name");
    return i.ToString();
  }
  public static string Said = "";
  public static void Close() { if (handle != IntPtr.Zero) { SwDeviceClose(handle); handle = IntPtr.Zero; } }
}
'@
function Code([string]$id) { (Get-CimInstance Win32_PnPEntity | Where-Object DeviceID -eq $id).ConfigManagerErrorCode }
function Steps { "$(Ask "[...document.querySelectorAll('#all-steps li')].map((l) => l.className + ': ' + l.innerText.replace(/\n/g, ' | ')).join('\n')")" }

$part = $root = $null
try {
  $part = [Part]::Make('ALYMAN test part', 'PCI\VEN_8086&DEV_A2A3'); [Part]::Said
  if (-not $part -or -not (WaitFor { (Code $part) -eq 28 } 20)) {
    "the first way gave $part, code $(Code $part)"; [Part]::Close()
    $part = $root = [Part]::MakeRoot('ALYMAN test part', 'PCI\VEN_8086&DEV_A2A3')
  }
  "made $part, Windows says code $(Code $part)"
  Check (WaitFor { (Code $part) -eq 28 } 20) "a part without a driver is there (code $(Code $part))"
  Open $app
  Check (WaitFor { "$(Ask "document.getElementById('all-title').textContent")" -match 'بد' } 30) 'the first page says that something needs a driver'
  Ask "document.getElementById('hero').innerText"
  Check (Ask "document.getElementById('hero').innerText.includes('ALYMAN test part')") 'and names it'
  Check (Ask "!document.getElementById('nav-n-pc').hidden") 'the side shows the number'

  '== one press'
  $clock = [Diagnostics.Stopwatch]::StartNew()
  Press "document.getElementById('all-run')"
  Check (WaitFor { Ask "document.querySelectorAll('#all-steps li').length === 5 && !document.getElementById('job').hidden" } 20) 'five steps are shown'
  Check (WaitFor { (Steps) -match 'Running' } 20) 'one of them runs'
  Check (Ask "document.getElementById('all-run').disabled") 'it cannot be pressed twice'
  $last = ''
  $done = WaitFor { $s = Steps; if ($s -ne $last) { $script:last = $s; Write-Host ('{0,5:N0} s' -f $clock.Elapsed.TotalSeconds) ($s -replace "`n", '  ·  ') }; Ask "!document.getElementById('job-close').hidden" } 840
  if (Ask "document.getElementById('job').classList.contains('folded')") { Press "document.getElementById('job-fold')" }
  $said = "$(JobText)"; ($said -split "`n") | ForEach-Object { "    $_" }
  Check $done 'it came to its end'
  'it took {0:N0} s' -f $clock.Elapsed.TotalSeconds
  Steps
  Check (-not ((Steps) -match 'Waiting|Running|Skipped')) 'every step was done'
  Check ((Code $part) -eq 0) "Windows runs the part now (code $(Code $part))"
  $d = Get-CimInstance Win32_PnPSignedDriver | Where-Object DeviceID -eq $part
  "its driver: $($d.DriverProviderName) $($d.DriverVersion) $($d.InfName), signed by $($d.Signer)"
  Check ($d.InfName -like 'oem*') 'with a driver that was not there before'
  $ready = "$(Ask "document.getElementById('stats').innerText")"; $ready
  Check ($ready -match '(\d+) من (\d+)' -and [int]$Matches[2] -ge 45 -and [int]$Matches[1] -ge [int]$Matches[2] - 2 -and [int]$Matches[1] -le [int]$Matches[2]) 'the phone modes are ready'
  $oem = @(Get-ChildItem "$env:windir\INF\oem*.inf" | Get-Content -Raw -ErrorAction SilentlyContinue)
  foreach ($id in 'VID_04E8&PID_685D', 'VID_0E8D&PID_0003', 'VID_05C6&PID_9008', 'VID_18D1&PID_4EE0', 'VID_1782&PID_4D00') { Check (@($oem | Where-Object { $_.ToUpperInvariant().Contains($id) }).Count -gt 0) "Windows has a driver for $id" }
  $open = @(Get-CimInstance Win32_PnPEntity | Where-Object { $_.ConfigManagerErrorCode -eq 28 } | ForEach-Object { "$($_.Name) $($_.DeviceID)" })
  "Windows says code 28 for: $($open -join '; ')"
  $title = "$(Ask "document.getElementById('all-title').textContent")"; $title
  Check (($open.Count -eq 0) -eq ($title -match 'كل شي معرّف')) 'the page says the same as Windows'
  if ($Shot) {
    Start-Sleep 1
    Add-Type -AssemblyName System.Drawing, System.Windows.Forms
    $r = [Windows.Forms.Screen]::PrimaryScreen.Bounds; $bmp = [Drawing.Bitmap]::new($r.Width, $r.Height)
    [Drawing.Graphics]::FromImage($bmp).CopyFromScreen(0, 0, 0, 0, $bmp.Size); $bmp.Save($Shot)
  }

  '== pressed again: nothing left to do'
  Press "document.getElementById('job-close')"
  $clock.Restart()
  Press "document.getElementById('all-run')"
  Start-Sleep 1
  WaitJob 240 | Select-Object -Last 12
  'the second time took {0:N0} s' -f $clock.Elapsed.TotalSeconds
  Check ($clock.Elapsed.TotalSeconds -lt 60) 'and is over soon'
  Close $app; Open $app
  Check (WaitFor { "$(Ask "document.getElementById('all-sub').textContent")" -match 'آخر مرة' } 30) 'it is still known after a start'
}
finally {
  Get-Process ALYMAN, msedgewebview2 -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
  [Part]::Close(); if ($root) { $null = pnputil /remove-device $root }
  Remove-Item $policy -Recurse -Force
  if (Test-Path "$station\logs\*.log") { 'log:'; Get-Content "$station\logs\*.log" -Encoding utf8 | Select-String 'خطأ|ERROR|WARN|تحذير' | Select-Object -First 40 }
}
if ($bad.Count) { $bad | ForEach-Object { "::error::$_" }; exit 1 }
'one press, and everything has its driver'
