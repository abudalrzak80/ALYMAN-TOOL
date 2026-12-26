# The window must never stay at «لحظة…». Runs the exe on a real Windows and does to its page what happens on a shop's PC:
# closed and opened again at once, a browser of the last run that hangs, a damaged browser folder, a browser that crashes,
# an emptied temporary folder.
param([Parameter(Mandatory)][string]$Exe, [string]$Only = '')
$ErrorActionPreference = 'Stop'
$station = Join-Path ([IO.Path]::GetTempPath()) ('alyman-page-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $station | Out-Null
$app = Join-Path $station 'ALYMAN.exe'
Copy-Item $Exe $app
Set-Content (Join-Path $station 'settings.json') '{ "autoHeal": false }' -Encoding utf8
$folder = Join-Path $env:LOCALAPPDATA 'ALYMAN'

Add-Type @'
using System; using System.Text; using System.Runtime.InteropServices;
public static class Win {
  delegate bool Each(IntPtr h, IntPtr p);
  [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, Each e, IntPtr p);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool IsHungAppWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("ntdll.dll")] public static extern int NtSuspendProcess(IntPtr h);
  [DllImport("user32.dll")] static extern bool EnumWindows(Each e, IntPtr p);
  [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int id);
  /// What a message box of this program says, or empty when there is none.
  public static string Box(int process) {
    string said = "";
    EnumWindows((w, p) => {
      int id; GetWindowThreadProcessId(w, out id); if (id != process) return true;
      var s = new StringBuilder(256); GetClassName(w, s, 256);
      if (s.ToString() == "#32770" && IsWindowVisible(w)) said = Says(w);
      return true; }, IntPtr.Zero);
    return said;
  }
  /// What the window says in the page's place, or empty when the page is there.
  public static string Says(IntPtr h) {
    string said = "";
    EnumChildWindows(h, (c, p) => {
      var s = new StringBuilder(256); GetClassName(c, s, 256);
      if (s.ToString().IndexOf("STATIC", StringComparison.OrdinalIgnoreCase) >= 0 && IsWindowVisible(c)) { var t = new StringBuilder(512); GetWindowText(c, t, 512); if (t.Length > 0) said = t.ToString(); }
      return true; }, IntPtr.Zero);
    return said;
  }
}
'@
$bad = [Collections.Generic.List[string]]::new()
function Own { @(Get-Process ALYMAN -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $app }) }
function Pages { @(Get-Process msedgewebview2 -ErrorAction SilentlyContinue) }
function Up { $o = Own; if ($o.Count -ne 1) { return $false }; $h = $o[0].MainWindowHandle; $h -ne 0 -and [Win]::IsWindowVisible($h) -and [Win]::Says($h) -eq '' -and (Pages).Count -ge 3 }
function WaitUp([int]$sec) { $c = [Diagnostics.Stopwatch]::StartNew(); while ($c.Elapsed.TotalSeconds -lt $sec) { if (Up) { return $c.Elapsed.TotalSeconds }; Start-Sleep -Milliseconds 200 }; -1 }
function Now { $o = Own; if ($o.Count -ne 1) { return 'the program is not running' }; $h = $o[0].MainWindowHandle; "it says '$([Win]::Says($h))', its message box '$([Win]::Box($o[0].Id))', hung: $([Win]::IsHungAppWindow($h)), $((Pages).Count) page processes" }
function Part([string]$name, [scriptblock]$do) { if (-not $Only -or $Only -eq $name) { "== $name"; & $do } }
function EndAll { Own | Stop-Process -Force; Pages | Stop-Process -Force -ErrorAction SilentlyContinue; Start-Sleep 1 }

try {
  Part 'quick' {
    $times = foreach ($i in 0..14) {
      Start-Process $app
      $t = WaitUp 30
      if ($t -lt 0) { $bad.Add("opened again at once ($i): no page after 30 s, $(Now)"); EndAll; continue }
      '{0:N1}' -f $t
      Own | Stop-Process -Force                         # its browser goes by itself a moment later: the next copy meets it
      Start-Sleep -Milliseconds (150 * ($i % 5))
    }
    "opened after (s): $($times -join ' ')"
    EndAll
  }
  Part 'stuck' {
    Start-Process $app
    if ((WaitUp 30) -lt 0) { $bad.Add("the first page did not open: $(Now)") }
    foreach ($p in Pages) { $null = [Win]::NtSuspendProcess($p.Handle) }
    Own | Stop-Process -Force
    Start-Sleep 1
    "left over: $((Pages).Count) page processes that hang"
    Start-Process $app
    $t = WaitUp 60
    if ($t -lt 0) { $bad.Add("a browser that hangs from the last run: no page after 60 s, $(Now)") } else { 'a browser that hangs from the last run: opened after {0:N1} s' -f $t }
    EndAll
  }
  Part 'folder' {
    Get-ChildItem $folder -Directory -Filter 'WebView2*' -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force
    New-Item -ItemType Directory (Join-Path $folder 'WebView2') -Force | Out-Null
    Set-Content (Join-Path $folder 'WebView2\EBWebView') 'not a folder'
    Start-Process $app
    $t = WaitUp 90
    if ($t -lt 0) { $bad.Add("a damaged browser folder: no page after 90 s, $(Now)") } else { 'a damaged browser folder: opened after {0:N1} s' -f $t }
    EndAll
    Get-ChildItem $folder -Filter 'WebView2*' -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force
  }
  Part 'temp' {
    # only Windows' own folders: a tool of the build machine must not lend its copy of the file
    $env:PATH = "$env:SystemRoot\System32;$env:SystemRoot"
    # started beside the clock, and the temporary folder is emptied before the window is opened for the first time
    Start-Process $app '--tray'
    Start-Sleep 8
    $unpacked = Join-Path $env:TEMP '.net\ALYMAN'
    "unpacked there: $((Get-ChildItem $unpacked -Recurse -File -ErrorAction SilentlyContinue).Name -join ', ')"
    Get-ChildItem $unpacked -Recurse -File -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
    "still there after it was emptied: $((Get-ChildItem $unpacked -Recurse -File -ErrorAction SilentlyContinue).Name -join ', ')"
    Start-Process $app
    $t = WaitUp 40
    if ($t -lt 0) { $bad.Add("the temporary folder was emptied: no page after 40 s, $(Now)") } else { 'the temporary folder was emptied: opened after {0:N1} s' -f $t }
    "its loader: $(((Own)[0].Modules | Where-Object ModuleName -eq 'WebView2Loader.dll').FileName)"
    EndAll
  }
  Part 'crash' {
    Start-Process $app
    if ((WaitUp 30) -lt 0) { $bad.Add("the first page did not open: $(Now)") }
    foreach ($i in 1..8) {
      Pages | Stop-Process -Force -ErrorAction SilentlyContinue
      Start-Sleep 1
      if ($i -lt 5 -and (WaitUp 30) -lt 0) { $bad.Add("the browser crashed ($i): no page after 30 s, $(Now)"); break }
    }
    "after 8 crashes $(Now)"
    # whatever happened: opened again from the desktop icon it is there
    $h = (Own)[0].MainWindowHandle
    $null = [Win]::PostMessage($h, 0x0112, [IntPtr]0xF060, [IntPtr]::Zero)
    Start-Sleep 2
    Start-Process $app
    $t = WaitUp 40
    if ($t -lt 0) { $bad.Add("opened again after crashes: no page after 40 s, $(Now)") } else { 'opened again after crashes: {0:N1} s' -f $t }
    EndAll
  }
}
finally {
  EndAll
  'log:'; Get-Content (Join-Path $station 'logs/*.log') -Encoding utf8 -ErrorAction SilentlyContinue | Where-Object { $_ -notmatch 'التحديث|سطح المكتب' }
}
if ($bad.Count) { $bad | ForEach-Object { "::error::$_" }; exit 1 }
'the page always came'
