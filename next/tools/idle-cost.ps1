# Runs the published exe on a real Windows and measures what it costs the PC while nothing happens. ALYMAN runs all day
# beside flashing tools: at rest it must do nothing that can be noticed. A shop PC stuttered because it did not.
# -Part rest:  opened, closed to the clock, opened again.   -Part trial: a new version that starts beside the clock.
param([Parameter(Mandatory)][string]$Exe, [ValidateSet('rest', 'trial')][string]$Part = 'rest', [string]$Shot = '', [int]$Seconds = 25)
$ErrorActionPreference = 'Stop'
$station = Join-Path ([IO.Path]::GetTempPath()) ('alyman-idle-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $station | Out-Null
$app = Join-Path $station 'ALYMAN.exe'
Copy-Item $Exe $app
# at rest means: nothing to repair (a bare build machine has no phone drivers at all)
Set-Content (Join-Path $station 'settings.json') '{ "autoHeal": false }' -Encoding utf8

Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Win {
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
}
'@
$bad = [Collections.Generic.List[string]]::new()
function Own { @(Get-Process ALYMAN -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $app }) }
# the machine runs no other WebView2 program, so every browser process is this copy's
function Pages { @(Get-Process msedgewebview2 -ErrorAction SilentlyContinue) }
function WaitFor([scriptblock]$ok, [int]$sec) { for ($i = 0; $i -lt $sec * 2; $i++) { if (& $ok) { return $true }; Start-Sleep -Milliseconds 500 }; $false }
function Snap {
  $o = Get-CimInstance Win32_Process -Filter "Name='ALYMAN.exe'" | Where-Object ExecutablePath -eq $app
  $w = Get-CimInstance Win32_Process -Filter "Name='msedgewebview2.exe'"
  @{ T = [DateTime]::UtcNow
     App = (($o | ForEach-Object { $_.KernelModeTime + $_.UserModeTime } | Measure-Object -Sum).Sum) / 1e7
     Web = (($w | ForEach-Object { $_.KernelModeTime + $_.UserModeTime } | Measure-Object -Sum).Sum) / 1e7
     Read = (($o | Measure-Object ReadTransferCount -Sum).Sum) / 1MB
     Mem = (($o | Measure-Object WorkingSetSize -Sum).Sum) / 1MB; WebMem = (($w | Measure-Object WorkingSetSize -Sum).Sum) / 1MB; WebN = @($w).Count }
}
function Rest([string]$what, [double]$maxCpu, [double]$maxReadMb) {
  $a = Snap; Start-Sleep $Seconds; $b = Snap
  $s = ($b.T - $a.T).TotalSeconds
  $cpu = 100 * ($b.App - $a.App) / $s; $web = 100 * ($b.Web - $a.Web) / $s; $read = $b.Read - $a.Read
  '{0,-20} ALYMAN {1:N2}% of one core, page {2:N2}%, read {3:N1} MB, memory {4:N0} + {5:N0} MB in {6} page processes' -f $what, $cpu, $web, $read, $b.Mem, $b.WebMem, $b.WebN
  if ($cpu -gt $maxCpu) { $bad.Add("$what`: ALYMAN used $([Math]::Round($cpu,2))% of a core at rest (limit $maxCpu%)") }
  if ($web -gt $maxCpu) { $bad.Add("$what`: the page used $([Math]::Round($web,2))% of a core at rest (limit $maxCpu%)") }
  if ($read -gt $maxReadMb) { $bad.Add("$what`: ALYMAN read $([Math]::Round($read,1)) MB at rest (limit $maxReadMb MB)") }
}

try {
  if ($Part -eq 'rest') {
    # 1) opened as usual; adb is fetched from Google 15 seconds after the start, and that is over by then
    Start-Process $app
    if (-not (WaitFor { (Pages).Count -ge 3 -and (Own).Count -eq 1 -and (Own)[0].MainWindowHandle -ne 0 } 60)) { throw 'the window or its page did not open' }
    Start-Sleep 25
    if ($Shot) {
      Add-Type -AssemblyName System.Drawing, System.Windows.Forms
      $r = [Windows.Forms.Screen]::PrimaryScreen.Bounds; $bmp = [Drawing.Bitmap]::new($r.Width, $r.Height)
      [Drawing.Graphics]::FromImage($bmp).CopyFromScreen(0, 0, 0, 0, $bmp.Size); $bmp.Save($Shot)
      # a page that is not drawn is one flat colour
      $colours = [Collections.Generic.HashSet[int]]::new()
      for ($x = 0; $x -lt $r.Width; $x += 7) { for ($y = 0; $y -lt $r.Height; $y += 7) { $null = $colours.Add($bmp.GetPixel($x, $y).ToArgb()) } }
      "window drawn with $($colours.Count) colours"
      if ($colours.Count -lt 40) { $bad.Add('the page is not drawn') }
    }
    Rest 'window open' 1.0 5

    # 2) closed to the clock (the X of the title bar)
    $h = (Own)[0].MainWindowHandle
    $null = [Win]::PostMessage($h, 0x0112, [IntPtr]0xF060, [IntPtr]::Zero)
    if (-not (WaitFor { -not [Win]::IsWindowVisible($h) } 10)) { $bad.Add('the X did not hide the window') }
    if ((Own).Count -ne 1) { throw 'the X ended the program instead of hiding it' }
    if (-not (WaitFor { (Pages).Count -eq 0 } 80)) { $bad.Add('the browser still runs a minute after the window was hidden') }
    Rest 'beside the clock' 0.5 2

    # 3) opened again from the desktop icon
    Start-Process $app
    $clock = [Diagnostics.Stopwatch]::StartNew()
    if (-not (WaitFor { (Pages).Count -ge 3 -and [Win]::IsWindowVisible($h) } 40)) { $bad.Add('the window did not come back') }
    'opened again after {0:N1} s' -f $clock.Elapsed.TotalSeconds
  }
  else {
    # a new version that starts beside the clock proves itself without ever showing a window, then lets its page go
    Copy-Item $app "$app.old"; Set-Content "$app.pending" @('99.0.0', '0')
    Start-Process $app '--tray'
    if (-not (WaitFor { -not (Test-Path "$app.pending") } 60)) { $bad.Add('a new version on trial beside the clock was never confirmed') }
    if ((Own).Count -ne 1) { throw 'the program ended' }
    if ((Own)[0].MainWindowHandle -ne 0) { $bad.Add('a start beside the clock showed a window') }
    if (-not (WaitFor { (Pages).Count -eq 0 } 90)) { $bad.Add('the browser still runs after a start beside the clock') }
    # never shown, it must still end when it is told to: the next update waits for that
    $h = [Win]::FindWindow([NullString]::Value, 'ALYMAN TOOL — اليمان للاتصالات')
    if ($h -eq [IntPtr]::Zero) { $bad.Add('no window hears Windows beside the clock') }
    $null = [Win]::PostMessage($h, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
    if (-not (WaitFor { (Own).Count -eq 0 } 10)) { $bad.Add('it did not end when it was told to') }
  }
}
finally {
  Own | Stop-Process -Force
  Start-Sleep 1
  'log:'; Get-Content (Join-Path $station 'logs/*.log') -Encoding utf8 -ErrorAction SilentlyContinue
}
if ($bad.Count) { $bad | ForEach-Object { "::error::$_" }; exit 1 }
'at rest ALYMAN costs nothing that can be noticed'
