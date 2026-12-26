# The network stick on a real Windows: the published exe started from a stick's folder must open only its small window,
# answer without internet help from anything but Windows, and leave nothing on the PC (no page, no start at logon, no
# scheduled task, no files outside the stick).
param([Parameter(Mandatory)][string]$Exe, [string]$Shot = '')
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = $utf8
$drive = Join-Path $env:SystemDrive ('stick-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$stick = Join-Path $drive 'ALYMAN-NET'
New-Item -ItemType Directory (Join-Path $stick 'drivers') | Out-Null
$app = Join-Path $stick 'ALYMAN.exe'
Copy-Item $Exe $app
[IO.File]::WriteAllText((Join-Path $stick 'alyman-net.json'), "{ `"format`": 1, `"made`": `"$([DateTime]::Now.ToString('s'))`", `"appVersion`": `"0`", `"exeSha256`": `"`", `"packages`": [] }", $utf8)
Add-Type @'
using System; using System.Text; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class Win {
  public delegate bool Each(IntPtr h, IntPtr l);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
  [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr h, Each e, IntPtr l);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
  public static string[] Texts(IntPtr h) { var all = new List<string>();
    EnumChildWindows(h, (c, l) => { if (IsWindowVisible(c)) { var s = new StringBuilder(400); GetWindowText(c, s, 400); if (s.Length > 0) all.Add(s.ToString()); } return true; }, IntPtr.Zero); return all.ToArray(); }
}
'@
$bad = [Collections.Generic.List[string]]::new()
function Check([bool]$ok, [string]$what) { if ($ok) { "  ok   $what" } else { "  BAD  $what"; $bad.Add($what) } }
function WaitFor([scriptblock]$ok, [int]$sec) { for ($i = 0; $i -lt $sec * 5; $i++) { if (& $ok) { return $true }; Start-Sleep -Milliseconds 200 }; $false }
function Window { [Win]::FindWindow([NullString]::Value, 'ALYMAN - تعاريف الشبكة') }
function Starts { @(Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run', 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue | ForEach-Object { $_.PSObject.Properties.Name }) + @((Get-ScheduledTask).TaskName) + @(Get-ChildItem ([Environment]::GetFolderPath('Desktop')), ([Environment]::GetFolderPath('CommonDesktopDirectory')), ([Environment]::GetFolderPath('Programs')) -ErrorAction SilentlyContinue | ForEach-Object Name) }
$before = Starts

try {
  $p = Start-Process $app -PassThru
  $clock = [Diagnostics.Stopwatch]::StartNew()
  if (-not (WaitFor { (Window) -ne 0 -and [Win]::IsWindowVisible((Window)) } 60)) { throw 'the window did not open' }
  'window after {0:N1} s' -f $clock.Elapsed.TotalSeconds
  Check (WaitFor { ([Win]::Texts((Window)) -join ' ').Contains('اليمان للاتصالات') } 60) 'the first look ends'
  $texts = [Win]::Texts((Window)); $texts | ForEach-Object { "    $_" }
  Check (($texts -contains 'افحص من جديد') -and ($texts -contains 'كمّل باقي التعاريف')) 'it is online here: the rest of the drivers is offered'
  Check (@(Get-CimInstance Win32_Process -Filter "Name='msedgewebview2.exe'").Count -eq 0) 'no page and no WebView2'
  if ($Shot) {
    Add-Type -AssemblyName System.Drawing, System.Windows.Forms
    $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds; $bmp = [Drawing.Bitmap]::new($b.Width, $b.Height)
    [Drawing.Graphics]::FromImage($bmp).CopyFromScreen(0, 0, 0, 0, $bmp.Size); $bmp.Save($Shot)
  }
  $second = Start-Process $app -PassThru
  Check ($second.WaitForExit(30000)) 'a second start does not open a second window'

  $null = [Win]::PostMessage((Window), 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
  Check ($p.WaitForExit(20000)) 'the X closes it, nothing stays beside the clock'
  $new = @(Starts | Where-Object { $_ -notin $before })
  Check ($new.Count -eq 0) "nothing starts with Windows and no shortcut: $new"
  $files = @(Get-ChildItem $stick -Force | ForEach-Object Name | Sort-Object)
  Check (@($files | Where-Object { $_ -notin 'ALYMAN.exe', 'alyman-net.json', 'drivers', 'logs', 'needed.json' }).Count -eq 0) "on the stick: $files"
  $log = Get-ChildItem (Join-Path $stick 'logs') -File | Get-Content -Raw -Encoding utf8
  Check ("$log".Contains('فلاشة الشبكة v') -and -not "$log".Contains($env:COMPUTERNAME) -and -not "$log".Contains($env:USERNAME)) 'its log is on the stick, without the PC''s or the user''s name'
  $later = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager' -Name PendingFileRenameOperations -ErrorAction SilentlyContinue).PendingFileRenameOperations
  $left = @(Get-ChildItem ([IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetTempPath()) '.net\ALYMAN'))) -Recurse -File -ErrorAction SilentlyContinue)
  $kept = @($left | Where-Object { $f = $_.FullName; -not ($later | Where-Object { $_ -and $_.EndsWith($f, [StringComparison]::OrdinalIgnoreCase) }) })
  Check ($kept.Count -eq 0) "$($left.Count) unpacked files left, they go at the next start of Windows: $($kept.FullName)"
}
finally {
  Get-CimInstance Win32_Process -Filter "Name='ALYMAN.exe'" | Where-Object { $_.ExecutablePath -eq $app } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
  Start-Sleep 1
  Remove-Item $drive -Recurse -Force -ErrorAction SilentlyContinue
}
if ($bad.Count) { throw "the network stick: $($bad -join '; ')" }
